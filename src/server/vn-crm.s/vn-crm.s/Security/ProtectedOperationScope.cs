using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.ServiceModel;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using Fields = vn_crm.s.Common.CrmConstants.Fields;

namespace vn_crm.s.Security
{
    internal static partial class ProtectedOperationScope
    {
        private const string QualificationScopeKey = "VN.Internal.QualificationWrite";
        private const string QualificationWriterKey = "VN.Internal.QualificationWriter";
        private const string QualificationMessageKey = "VN.Internal.QualificationMessage";
        private const string QualifiedOpportunityKey = "VN.Internal.QualifiedOpportunity";
        private const string QualificationBusinessUnitKey = "VN.Internal.QualificationBusinessUnit";
        private const int MaxScopePayloadCharacters = 131072;

        private static readonly string[] QualificationMarkers =
        {
            QualificationScopeKey, QualificationWriterKey, QualificationMessageKey, QualificationBusinessUnitKey,
            QualifiedOpportunityKey
        };

        private static readonly HashSet<string> QualificationOpportunityFields = new HashSet<string>(StringComparer.Ordinal)
        {
            Fields.Name, Fields.Account, Fields.PrimaryContact, Fields.OriginatingLead, Fields.OwnerId,
            Fields.TransactionCurrencyId, Fields.StateCode, Fields.StatusCode, Fields.Stage, Fields.Probability,
            Fields.ExpectedCloseDate, Fields.Total, Fields.MaxDiscount, Fields.CommandSequence, Fields.LastProgressOn,
            Fields.StageEnteredOn, Fields.Need, Fields.NextStep, Fields.NextFollowUpDate, Fields.Budget,
            Fields.BuyingTargetDate, Fields.ProcessId
        };

        private static readonly HashSet<string> QualificationLeadFields = new HashSet<string>(StringComparer.Ordinal)
        {
            Fields.Account, Fields.Contact, Fields.Opportunity, Fields.QualifiedOn, Fields.StateCode, Fields.StatusCode
        };

        private static readonly HashSet<string> QualificationBpfFields = new HashSet<string>(StringComparer.Ordinal)
        {
            Fields.BpfOpportunity, Fields.ActiveStageId, Fields.TraversedPath
        };

        private static bool IsValidRoot(IPluginExecutionContext context)
        {
            return IsSynchronousMainOperation(context) &&
                   context.UserId != Guid.Empty &&
                   context.UserId == context.InitiatingUserId;
        }

        private static bool IsSynchronousMainOperation(IPluginExecutionContext context)
        {
            return context != null &&
                   context.Stage == CrmConstants.Pipeline.MainOperation &&
                   context.Mode == CrmConstants.Pipeline.Synchronous &&
                   context.IsInTransaction;
        }

        private static bool IsRecognizedOpportunityCommand(IPluginExecutionContext context, Guid opportunityId)
        {
            if (!IsValidRoot(context))
                return false;

            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is EntityReference target))
                return false;

            if (target.LogicalName != CrmConstants.Tables.Opportunity || target.Id != opportunityId)
                return false;

            if (context.MessageName == CrmConstants.CustomApis.TransitionOpportunity)
            {
                if (!context.InputParameters.Contains("Command"))
                    return false;

                string command = context.InputParameters["Command"] as string;

                return command == "Advance" || command == "Won" || command == "Lost";
            }

            if (context.MessageName == CrmConstants.CustomApis.EditOpportunityLine)
            {
                if (!context.InputParameters.Contains("Operation"))
                    return false;

                string operation = context.InputParameters["Operation"] as string;

                return operation == "Add" || operation == "Remove";
            }
            if (context.MessageName == CrmConstants.CustomApis.ManageDealApproval)
            {
                string operation = context.InputParameters.TryGetValue(CrmConstants.Parameters.Operation, out object value) ? value as string : null;

                return operation == "Submit" || operation == "Cancel";
            }

            return false;
        }

        private static bool IsSequenceOnlyUpdate(Entity target)
        {
            return target != null &&
                   target.LogicalName == CrmConstants.Tables.Opportunity &&
                   target.Id != Guid.Empty &&
                   target.Attributes.Count == 1 &&
                   target.Contains(CrmConstants.Fields.CommandSequence) &&
                   target[CrmConstants.Fields.CommandSequence] is int sequence &&
                   sequence > 0;
        }

        public static void ExecuteOpportunitySequenceUpdate(PluginContext plugin, UpdateRequest request)
        {
            IPluginExecutionContext context = plugin.Context;
            Entity target = request.Target;

            if (!IsSequenceOnlyUpdate(target) ||
                !IsRecognizedOpportunityCommand(context, target.Id) ||
                request.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches ||
                string.IsNullOrWhiteSpace(target.RowVersion) ||
                context.SharedVariables.Contains(LatchedOpportunityKey))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Unauthorized Opportunity sequence operation.",
                    context.CorrelationId);
            }

            if (context.MessageName == CrmConstants.CustomApis.TransitionOpportunity)
                TraceTransitionDispatchContext(plugin.Tracing, "issuing API", context);
            else
                plugin.Tracing.Trace("{0} dispatching conditional Opportunity sequence Update. CorrelationId: {1}",
                    context.MessageName == CrmConstants.CustomApis.ManageDealApproval ? "EXT13" : "EXT12", context.CorrelationId);

            CallerAuthorization.GetInitiatingUserService(plugin).Execute(request);
            context.SharedVariables.Add(LatchedOpportunityKey, target.Id);
        }

        private static bool IsQualificationRoot(IPluginExecutionContext context, out EntityReference lead)
        {
            lead = null;
            return IsValidRoot(context) && TryReadQualificationBinding(context, out lead);
        }

        private static bool TryReadQualificationBinding(IPluginExecutionContext context, out EntityReference lead)
        {
            lead = null;
            if (context == null || context.MessageName != CrmConstants.CustomApis.QualifyLead)
                return false;

            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is EntityReference target))
                return false;

            if (target.LogicalName != CrmConstants.Tables.Lead || target.Id == Guid.Empty)
                return false;

            lead = target;
            return true;
        }

        private static bool IsQualificationBpfCreate(IPluginExecutionContext context)
        {
            return context.MessageName == CrmConstants.Messages.Create &&
                   context.PrimaryEntityName == CrmConstants.Tables.OpportunityBpf;
        }

        private static bool IsNativeBpfQualificationAncestor(IPluginExecutionContext child, IPluginExecutionContext root)
        {
            // This recognizes the observed native wrapper shape only. Authorization still
            // requires the registered EXT10 handler, original caller and configured writer.
            // The actual EXT10 entry point and every issuing helper retain IsValidRoot.
            IPluginExecutionContext wrapper = child.ParentContext;
            return IsQualificationBpfCreate(child) &&
                   wrapper != null && wrapper != root && wrapper.ParentContext == root &&
                   IsSynchronousMainOperation(wrapper) &&
                   wrapper.MessageName == child.MessageName &&
                   wrapper.PrimaryEntityName == child.PrimaryEntityName &&
                   wrapper.UserId == child.UserId &&
                   SharesTransactionIdentity(child, wrapper) &&
                   SharesTransactionIdentity(child, root) &&
                   IsSynchronousMainOperation(root) &&
                   root.PrimaryEntityName == CrmConstants.Tables.Lead &&
                   TryReadQualificationBinding(root, out EntityReference lead) &&
                   (root.PrimaryEntityId == Guid.Empty || root.PrimaryEntityId == lead.Id);
        }

        public static bool IsAuthorizedProtectedWrite(IPluginExecutionContext context, ITracingService tracing, PluginContext plugin)
        {
            if (tracing != null)
            {
                context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object target);
                tracing.Trace("PL02 checking protected scope for {0} {1}. Stage={2}; mode={3}; transaction={4}; Target={5}. CorrelationId: {6}",
                    context.MessageName, context.PrimaryEntityName, context.Stage, context.Mode, context.IsInTransaction,
                    target is Entity row ? DescribeFields(row) : DescribeValue(target), context.CorrelationId);
            }

            if (!TryResolveNestedRoot(context, tracing, out IPluginExecutionContext root))
                return false;

            if (root.MessageName == CrmConstants.CustomApis.TransitionOpportunity)
            {
                if (plugin != null && IsAuthorizedNativeTransitionWrite(plugin, root))
                    return true;

                throw CrmExeption.Create("CRM006", "This operation requires an authorized CRM server command.", context.CorrelationId);
            }

            if (root.MessageName == CrmConstants.CustomApis.EditOpportunityLine)
                return plugin != null && IsAuthorizedNativeLineWrite(plugin, root);

            if (root.MessageName == CrmConstants.CustomApis.ManageDealApproval)
            {
                if (plugin != null && IsAuthorizedNativeApprovalWrite(plugin, root))
                    return true;
                throw CrmExeption.Create("CRM013", "This approval write requires an authorized CRM server command.", context.CorrelationId);
            }

            if (root.MessageName != CrmConstants.CustomApis.QualifyLead)
                return false;
            if (tracing != null)
            {
                TraceQualificationDispatchContext(tracing, "receiving API ancestor", root);
                if (context.ParentContext != root)
                    TraceQualificationDispatchContext(tracing, "receiving native wrapper", context.ParentContext);
                TraceQualificationDispatchContext(tracing, "receiving child", context);
                TraceScopeMarkers(tracing, "verified API root", root, context, QualificationMarkers);
                if (context.ParentContext != root)
                    TraceScopeMarkers(tracing, "native wrapper", context.ParentContext, context, QualificationMarkers);
                TraceScopeMarkers(tracing, "child", context, context, QualificationMarkers);
            }

            // The actual BPF Create must be independently verified using the configured
            // writer even when a scope marker is available. A reconstructed ancestor's
            // UserId cannot establish that the signed API originally ran as the caller.
            bool requiresNative = !IsValidRoot(root) ||
                                  (IsQualificationBpfCreate(context) && plugin != null) ||
                                  !root.SharedVariables.Contains(QualificationScopeKey);
            bool accepted = !requiresNative
                ? IsAuthorizedQualificationWrite(context, root, tracing)
                : plugin != null && IsAuthorizedNativeQualificationWrite(plugin, root, tracing);

            if (accepted && context.MessageName == CrmConstants.Messages.Create &&
                context.PrimaryEntityName == CrmConstants.Tables.Opportunity)
                StampInitialProgress((Entity)context.InputParameters[CrmConstants.Parameters.Target]);

            // This Lead column is writable in Dataverse. Preserve its persisted value
            // by excluding the echo from the approved qualification update.
            if (accepted && context.MessageName == CrmConstants.Messages.Update &&
                context.PrimaryEntityName == CrmConstants.Tables.Lead)
                ((Entity)context.InputParameters[CrmConstants.Parameters.Target]).Attributes.Remove(Fields.TimeZoneRuleVersionNumber);

            return accepted;
        }

        private static bool TryResolveNestedRoot(IPluginExecutionContext context, ITracingService tracing,
            out IPluginExecutionContext root)
        {
            root = null;
            if (context.Stage != CrmConstants.Pipeline.PreOperation ||
                context.Mode != CrmConstants.Pipeline.Synchronous || !context.IsInTransaction)
                return DenyProtectedWrite(context, tracing, "child must be synchronous transactional PreOperation");

            IPluginExecutionContext parent = context.ParentContext;
            TraceParent(tracing, "parent", context, parent);
            if (!SharesTransactionIdentity(context, parent))
                return DenyProtectedWrite(context, tracing, "parent absent or organization, correlation, or initiating user mismatch");

            if (IsProtectedApiMessage(parent.MessageName))
            {
                root = parent;
            }
            else
            {
                if (parent.Stage != CrmConstants.Pipeline.MainOperation || parent.Mode != CrmConstants.Pipeline.Synchronous ||
                    !parent.IsInTransaction || parent.MessageName != context.MessageName ||
                    parent.PrimaryEntityName != context.PrimaryEntityName || parent.UserId != context.UserId)
                    return DenyProtectedWrite(context, tracing, "parent is neither a protected API nor the same native request");

                EntityReference childTarget = ReadTargetReference(context);
                if (childTarget == null || childTarget.Id == Guid.Empty ||
                    (parent.PrimaryEntityId != Guid.Empty && parent.PrimaryEntityId != childTarget.Id) ||
                    (parent.InputParameters.Contains(CrmConstants.Parameters.Target) &&
                     !SameReference(ReadTargetReference(parent), childTarget)))
                    return DenyProtectedWrite(context, tracing, "native wrapper Target identity mismatch");

                root = parent.ParentContext;
                TraceParent(tracing, "API ancestor", context, root);
                if (!SharesTransactionIdentity(context, root))
                    return DenyProtectedWrite(context, tracing, "API ancestor absent or organization, correlation, or initiating user mismatch");
            }

            if (!IsValidRoot(root) || !IsProtectedApiMessage(root.MessageName))
            {
                if (IsNativeBpfQualificationAncestor(context, root))
                    tracing?.Trace("PL02 EXT10 BPF ancestor requires independent native verification. AncestorUserIsInitiator={0}; AncestorUserEmpty={1}; ChildUserIsInitiator={2}; correlation={3}.",
                        root.UserId == root.InitiatingUserId, root.UserId == Guid.Empty,
                        context.UserId == context.InitiatingUserId, context.CorrelationId);
                else if (!IsNativeTransitionBpfAncestor(context, root) && !IsNativeLineApprovalAncestor(context, root) &&
                         !IsNativeApprovalWriterAncestor(context, root))
                    return DenyProtectedWrite(context, tracing, "root is not a recognized synchronous caller-owned API MainOperation");
            }

            return true;
        }

        internal static bool TryMatchLeadDisqualificationCallback(IPluginExecutionContext context,
            ITracingService tracing, out EntityReference lead, out Entity innerTarget)
        {
            lead = null;
            innerTarget = null;
            context.InputParameters.TryGetValue("EntityMoniker", out object moniker);
            context.InputParameters.TryGetValue("State", out object state);
            context.InputParameters.TryGetValue("Status", out object status);
            EntityReference reference = moniker as EntityReference;
            bool callbackMessage = context.MessageName == CrmConstants.Messages.SetStateDynamicEntity;
            bool leadTable = context.PrimaryEntityName == CrmConstants.Tables.Lead;
            bool callerMatches = context.UserId != Guid.Empty && context.UserId == context.InitiatingUserId;
            bool validMoniker = reference != null && reference.LogicalName == CrmConstants.Tables.Lead &&
                reference.Id != Guid.Empty;
            bool leadMatches = validMoniker &&
                (context.PrimaryEntityId == Guid.Empty || context.PrimaryEntityId == reference.Id);
            bool destinationMatches = IsLeadDisqualificationDestination(state, status);

            tracing?.Trace("PL02 BR07 callback check. LegacyMessageMatches={0}; LeadTable={1}; Transaction={2}; " +
                "CallerMatches={3}; MonikerType={4}; ValidLeadMoniker={5}; PrimaryIdPresent={6}; LeadMatches={7}; " +
                "State={8}; Status={9}; DestinationMatches={10}. CorrelationId: {11}",
                callbackMessage, leadTable, context.IsInTransaction, callerMatches, DescribeValue(moniker),
                validMoniker, context.PrimaryEntityId != Guid.Empty, leadMatches, DescribeLeadLifecycleChoice(state),
                DescribeLeadLifecycleChoice(status), destinationMatches, context.CorrelationId);
            if (!callbackMessage || !leadTable || !context.IsInTransaction ||
                !callerMatches || !leadMatches || !destinationMatches)
                return false;

            IPluginExecutionContext wrapper = context.ParentContext;
            IPluginExecutionContext request = wrapper?.ParentContext;
            bool wrapperMatches = IsMatchingLeadDisqualificationUpdate(context, wrapper, reference, tracing, isInner: true, out Entity wrapperTarget);
            bool requestMatches = IsMatchingLeadDisqualificationUpdate(context, request, reference, tracing, isInner: false, out _);
            bool extraAncestor = request?.ParentContext != null;
            tracing?.Trace("PL02 BR07 ancestry check. InnerMatches={0}; OuterMatches={1}; ExtraAncestor={2}. CorrelationId: {3}",
                wrapperMatches, requestMatches, extraAncestor, context.CorrelationId);
            if (!wrapperMatches || !requestMatches || extraAncestor)
                return false;

            lead = reference;
            innerTarget = wrapperTarget;
            return true;
        }

        internal static string DescribeLeadLifecycleChoice(object value)
        {
            return value is OptionSetValue choice ? choice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) :
                DescribeValue(value);
        }

        private static bool IsMatchingLeadDisqualificationUpdate(IPluginExecutionContext child,
            IPluginExecutionContext update, EntityReference lead, ITracingService tracing, bool isInner, out Entity target)
        {
            target = null;
            string frame = isInner ? "inner Update" : "outer Update";
            TraceParent(tracing, "BR07 " + frame, child, update);
            if (update == null)
                return false;

            bool targetPresent = update.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input);
            target = input as Entity;
            object state = null;
            object status = null;
            bool statePresent = target != null && target.Attributes.TryGetValue(CrmConstants.Fields.StateCode, out state);
            bool statusPresent = target != null && target.Attributes.TryGetValue(CrmConstants.Fields.StatusCode, out status);
            bool mainOperation = IsSynchronousMainOperation(update);
            bool transactionIdentityMatches = SharesTransactionIdentity(child, update);
            bool writerMatches = update.UserId == child.UserId;
            bool messageMatches = update.MessageName == CrmConstants.Messages.Update;
            bool tableMatches = update.PrimaryEntityName == lead.LogicalName;
            bool primaryIdMatches = update.PrimaryEntityId == Guid.Empty || update.PrimaryEntityId == lead.Id;
            bool targetMatches = target != null && SameReference(target.ToEntityReference(), lead);
            bool destinationMatches = IsLeadDisqualificationDestination(state, status);

            tracing?.Trace("PL02 BR07 {0} check. MainOperation={1}; TransactionIdentityMatches={2}; WriterMatches={3}; " +
                "MessageMatches={4}; TableMatches={5}; PrimaryIdPresent={6}; PrimaryIdMatches={7}; " +
                "TargetPresent={8}; TargetType={9}; TargetMatches={10}; Fields={11}; " +
                "StatePresent={12}; State={13}; StatusPresent={14}; Status={15}; DestinationMatches={16}. CorrelationId: {17}",
                frame, mainOperation, transactionIdentityMatches, writerMatches, messageMatches, tableMatches,
                update.PrimaryEntityId != Guid.Empty, primaryIdMatches, targetPresent, DescribeValue(input),
                targetMatches, target == null ? "(unavailable)" : DescribeFields(target), statePresent,
                DescribeLeadLifecycleChoice(state), statusPresent, DescribeLeadLifecycleChoice(status),
                destinationMatches, child.CorrelationId);
            if (!mainOperation || !transactionIdentityMatches || !writerMatches || !messageMatches || !tableMatches ||
                !primaryIdMatches || !targetMatches || !destinationMatches)
                return false;

            foreach (var field in target.Attributes)
            {
                if (field.Key == Fields.StateCode || field.Key == Fields.StatusCode ||
                    (!isInner && EntitySnapshotHelper.IsSystemAuditField(field.Key)))
                    continue;
                if (field.Key == CrmConstants.Fields.LeadId && EntitySnapshotHelper.IsPrimaryIdValue(field.Value, lead.Id))
                    continue;
                // Only the inner native frame can echo fields generated during the guarded Update.
                if (isInner && IsLeadDisqualificationEcho(field.Key))
                    continue;
                tracing?.Trace("PL02 BR07 {0} rejected Target field {1}:{2}. CorrelationId: {3}",
                    frame, field.Key, DescribeValue(field.Value), child.CorrelationId);
                return false;
            }
            return true;
        }

        private static bool IsLeadDisqualificationEcho(string field)
        {
            switch (field)
            {
                case Fields.DisqualificationComments:
                case Fields.DisqualifiedOn:
                case Fields.TransactionCurrencyId:
                case Fields.Budget:
                case "vn_budget_base":
                case "exchangerate":
                case "modifiedby":
                case "modifiedon":
                case "modifiedonbehalfby":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool MatchesLeadDisqualificationEchoes(IPluginExecutionContext context,
            ITracingService tracing, Entity target, Entity saved)
        {
            // The ordinary Update guard is the only path that can stamp Disqualified On.
            // A timestamp is corroboration within the matched native chain, never an authorization marker.
            bool hasComments = target.Contains(Fields.DisqualificationComments);
            bool hasStamp = target.Contains(Fields.DisqualifiedOn);
            if (hasComments != hasStamp || (hasStamp && !target.Contains("modifiedon")))
                return DenyProtectedWrite(context, tracing, "BR07 inner Update has incomplete disqualification echoes");

            DateTime now = DateTime.UtcNow;
            foreach (var field in target.Attributes)
            {
                if (!IsLeadDisqualificationEcho(field.Key))
                    continue;

                saved.Attributes.TryGetValue(field.Key, out object persisted);
                bool matches;
                switch (field.Key)
                {
                    case Fields.DisqualificationComments:
                        matches = field.Value is string comments && persisted is string savedComments &&
                            string.Equals(comments, savedComments.Trim(), StringComparison.Ordinal);
                        break;
                    case Fields.DisqualifiedOn:
                    case "modifiedon":
                        matches = field.Value is DateTime timestamp && timestamp.Kind != DateTimeKind.Local &&
                            timestamp >= now.AddMinutes(-5) && timestamp <= now.AddSeconds(5);
                        break;
                    case "modifiedby":
                        matches = field.Value is EntityReference modifier && modifier.LogicalName == CrmConstants.Tables.SystemUser &&
                            modifier.Id == context.UserId;
                        break;
                    case "modifiedonbehalfby":
                        matches = field.Value == null;
                        break;
                    case Fields.TransactionCurrencyId:
                        matches = field.Value is EntityReference currency && currency.LogicalName == CrmConstants.Tables.Currency &&
                            SameReference(currency, persisted as EntityReference);
                        break;
                    case "exchangerate":
                        matches = field.Value is decimal rate && rate > 0 && persisted is decimal savedRate && rate == savedRate;
                        break;
                    default: // Budget and Budget (Base) carry nullable Money.
                        matches = (field.Value == null && persisted == null) ||
                            (field.Value is Money budget && persisted is Money savedBudget && budget.Value == savedBudget.Value);
                        break;
                }
                if (!matches)
                    return DenyProtectedWrite(context, tracing,
                        "BR07 inner Update echo does not match " + field.Key + ":" + DescribeValue(field.Value));
            }
            return true;
        }

        private static bool IsLeadDisqualificationDestination(object state, object status)
        {
            return state is OptionSetValue stateChoice && stateChoice.Value == CrmConstants.RecordState.Inactive &&
                status is OptionSetValue statusChoice && statusChoice.Value == CrmConstants.LeadStatus.Disqualified;
        }

        private static bool IsProtectedApiMessage(string message)
        {
            return message == CrmConstants.CustomApis.QualifyLead ||
                   message == CrmConstants.CustomApis.TransitionOpportunity ||
                   message == CrmConstants.CustomApis.EditOpportunityLine ||
                   message == CrmConstants.CustomApis.ManageDealApproval;
        }

        private static bool SharesTransactionIdentity(IPluginExecutionContext child, IPluginExecutionContext other)
        {
            return other != null && child.OrganizationId != Guid.Empty && child.CorrelationId != Guid.Empty &&
                   child.InitiatingUserId != Guid.Empty && other.OrganizationId == child.OrganizationId &&
                   other.CorrelationId == child.CorrelationId && other.InitiatingUserId == child.InitiatingUserId;
        }

        private static EntityReference ReadTargetReference(IPluginExecutionContext context)
        {
            if (!context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object target))
                return null;

            return target is Entity row ? row.ToEntityReference() : target as EntityReference;
        }

        private static void TraceParent(ITracingService tracing, string role, IPluginExecutionContext child,
            IPluginExecutionContext observed)
        {
            if (observed == null)
            {
                tracing?.Trace("PL02 {0} absent. CorrelationId: {1}", role, child.CorrelationId);
                return;
            }

            tracing?.Trace("PL02 {0}: message={1}; table={2}; stage={3}; mode={4}; transaction={5}; same organization={6}; same correlation={7}; same initiating user={8}; same executing user={9}; CorrelationId: {10}",
                role, observed.MessageName, observed.PrimaryEntityName, observed.Stage, observed.Mode, observed.IsInTransaction,
                observed.OrganizationId == child.OrganizationId, observed.CorrelationId == child.CorrelationId,
                observed.InitiatingUserId == child.InitiatingUserId, observed.UserId == child.UserId, child.CorrelationId);
        }

        private static void TraceQualificationDispatchContext(ITracingService tracing, string role, IPluginExecutionContext context)
        {
            if (tracing == null)
                return;

            EntityReference extension = context.OwningExtension;
            tracing.Trace("EXT10 dispatch context at {0}. Message={1}; stage={2}; requestId={3}; extensionTable={4}; extensionId={5}. CorrelationId: {6}",
                role, context.MessageName, context.Stage, context.RequestId?.ToString("D") ?? "(absent)",
                extension?.LogicalName ?? "(absent)", extension?.Id.ToString("D") ?? "(absent)", context.CorrelationId);
        }

        private static bool DenyProtectedWrite(IPluginExecutionContext context, ITracingService tracing, string reason)
        {
            tracing?.Trace("PL02 declined protected scope for {0} {1}: {2}. CorrelationId: {3}",
                context.MessageName, context.PrimaryEntityName, reason, context.CorrelationId);
            return false;
        }

        private static string DescribeFields(Entity row)
        {
            return string.Join(", ", row.Attributes.OrderBy(field => field.Key, StringComparer.Ordinal)
                .Select(field => field.Key + ":" + DescribeValue(field.Value)));
        }

        private static string DescribeValue(object value)
        {
            return value?.GetType().Name ?? "null";
        }

        private static void TraceScopeMarkers(ITracingService tracing, string location, IPluginExecutionContext observed,
            IPluginExecutionContext operation, string[] keys)
        {
            if (tracing == null)
                return;

            string markers = string.Join("; ", keys.Select(key =>
            {
                bool present = observed.SharedVariables.Contains(key);
                return key + " present=" + present + ", type=" +
                    (present ? DescribeValue(observed.SharedVariables[key]) : "(absent)");
            }));
            tracing.Trace("PL02 scope markers at {0}: {1}. CorrelationId: {2}", location, markers, operation.CorrelationId);
        }

        private static bool MatchesProtectedPayload(IPluginExecutionContext context, ITracingService tracing,
            Entity actual, Entity expected, bool allowSubset = false)
        {
            foreach (var attribute in actual.Attributes)
            {
                if (!expected.Attributes.TryGetValue(attribute.Key, out object authorizedValue))
                    return DenyProtectedWrite(context, tracing,
                        "unexpected Target field " + attribute.Key + ":" + DescribeValue(attribute.Value));

                if (!SameValue(attribute.Value, authorizedValue))
                    return DenyProtectedWrite(context, tracing, "Target value mismatch for " + attribute.Key +
                        " (expected " + DescribeValue(authorizedValue) + ", received " + DescribeValue(attribute.Value) + ")");
            }

            if (!allowSubset && actual.Attributes.Count != expected.Attributes.Count)
            {
                string missing = string.Join(", ", expected.Attributes.Keys.Where(field => !actual.Contains(field)));
                return DenyProtectedWrite(context, tracing, "missing authorized Target fields: " + missing);
            }

            return true;
        }

        private static bool SameReference(EntityReference first, EntityReference second)
        {
            return first != null &&
                   second != null &&
                   first.Id != Guid.Empty &&
                   first.Id == second.Id &&
                   first.LogicalName == second.LogicalName;
        }

        private static bool SameValue(object first, object second)
        {
            if (first is EntityReference firstReference && second is EntityReference secondReference)
                return SameReference(firstReference, secondReference);

            if (first is OptionSetValue firstChoice && second is OptionSetValue secondChoice)
                return firstChoice.Value == secondChoice.Value;

            if (first is Money firstMoney && second is Money secondMoney)
                return firstMoney.Value == secondMoney.Value;

            return Equals(first, second);
        }

        private static DataContractSerializer CreateScopeSerializer()
        {
            return new DataContractSerializer(typeof(Entity), new DataContractSerializerSettings
            {
                MaxItemsInObjectGraph = 512,
                IgnoreExtensionDataObject = true
            });
        }

        private static string SerializeScopePayload(Entity target)
        {
            using (StringWriter text = new StringWriter())
            {
                XmlWriterSettings settings = new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize };
                using (XmlWriter writer = XmlWriter.Create(text, settings))
                    CreateScopeSerializer().WriteObject(writer, target);

                string payload = text.ToString();
                if (payload.Length > MaxScopePayloadCharacters)
                    throw new SerializationException("Protected scope payload exceeds its size limit.");

                return payload;
            }
        }

        private static Entity DeserializeScopePayload(string payload)
        {
            XmlReaderSettings settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxScopePayloadCharacters
            };

            using (StringReader text = new StringReader(payload))
            using (XmlReader reader = XmlReader.Create(text, settings))
            {
                Entity target = (Entity)CreateScopeSerializer().ReadObject(reader);
                if (target == null || reader.MoveToContent() != XmlNodeType.None)
                    throw new SerializationException("Invalid protected scope payload.");

                return target;
            }
        }

        private static bool TryReadScopePayload(IPluginExecutionContext context, IPluginExecutionContext root,
            ITracingService tracing, string key, out Entity target)
        {
            target = null;
            // The marker is authoritative only on the already verified API root.
            if (!root.SharedVariables.Contains(key))
                return DenyProtectedWrite(context, tracing, key + " absent on verified API root");

            object marker = root.SharedVariables[key];
            if (!(marker is string payload))
                return DenyProtectedWrite(context, tracing, key + " present on verified API root with type " + DescribeValue(marker));

            if (string.IsNullOrWhiteSpace(payload) || payload.Length > MaxScopePayloadCharacters)
                return DenyProtectedWrite(context, tracing, key + " has an invalid string size");

            try
            {
                target = DeserializeScopePayload(payload);
                return true;
            }
            catch (SerializationException)
            {
                return DenyProtectedWrite(context, tracing, key + " does not contain a supported Entity snapshot");
            }
            catch (XmlException)
            {
                return DenyProtectedWrite(context, tracing, key + " contains malformed XML");
            }
        }

        private static Entity CopyProtectedBusinessPayload(Entity target)
        {
            string primaryId;
            switch (target.LogicalName)
            {
                case CrmConstants.Tables.Lead:
                    primaryId = Fields.LeadId;
                    break;
                case CrmConstants.Tables.Opportunity:
                    primaryId = Fields.OpportunityId;
                    break;
                case CrmConstants.Tables.OpportunityBpf:
                    primaryId = "businessprocessflowinstanceid";
                    break;
                case CrmConstants.Tables.OpportunityLine:
                    primaryId = Fields.OpportunityLineId;
                    break;
                case CrmConstants.Tables.ApprovalRequest:
                    primaryId = "vn_approvalrequestid";
                    break;
                default:
                    return target;
            }

            Entity payload = new Entity(target.LogicalName, target.Id) { RowVersion = target.RowVersion };
            foreach (var attribute in target.Attributes)
            {
                if (EntitySnapshotHelper.IsSystemAuditField(attribute.Key) ||
                    (string.Equals(attribute.Key, primaryId, StringComparison.OrdinalIgnoreCase) &&
                     EntitySnapshotHelper.IsPrimaryIdValue(attribute.Value, target.Id)))
                    continue;

                payload[attribute.Key] = attribute.Value;
            }

            return payload;
        }

        private static void BeginQualificationWrite(PluginContext plugin, Entity target, string message, Guid writerId,
            Guid businessUnitId = default(Guid))
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out _) ||
                target == null || target.Id == Guid.Empty ||
                !HasQualificationFields(target, message) ||
                writerId == Guid.Empty ||
                context.SharedVariables.Contains(QualificationScopeKey) ||
                context.SharedVariables.Contains(QualificationBusinessUnitKey))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid protected qualification operation.",
                    context.CorrelationId);
            }

            context.SharedVariables.Add(QualificationScopeKey, SerializeScopePayload(target));
            context.SharedVariables.Add(QualificationMessageKey, message);
            context.SharedVariables.Add(QualificationWriterKey, writerId);
            if (businessUnitId != Guid.Empty)
                context.SharedVariables.Add(QualificationBusinessUnitKey, businessUnitId);
            if (plugin.Tracing != null)
            {
                plugin.Tracing.Trace("EXT10 dispatching scoped {0} {1}. Authorized fields: {2}. CorrelationId: {3}",
                    message, target.LogicalName, DescribeFields(target), context.CorrelationId);
                TraceScopeMarkers(plugin.Tracing, "issuing API root", context, context, QualificationMarkers);
            }
        }

        private static bool HasQualificationFields(Entity target, string message, bool allowLeadSubset = false)
        {
            HashSet<string> fields;
            if (message == CrmConstants.Messages.Create && target.LogicalName == CrmConstants.Tables.Opportunity)
            {
                fields = QualificationOpportunityFields;
            }
            else if (message == CrmConstants.Messages.Create && target.LogicalName == CrmConstants.Tables.OpportunityBpf)
            {
                fields = QualificationBpfFields;
                if (target.Attributes.Count != fields.Count)
                    return false;
            }
            else if (message == CrmConstants.Messages.Update && target.LogicalName == CrmConstants.Tables.Lead)
            {
                fields = QualificationLeadFields;
                // Dataverse can dispatch state/status separately from the other Lead attributes.
                if (!allowLeadSubset && target.Attributes.Count != fields.Count)
                    return false;
            }
            else
            {
                return false;
            }

            foreach (string field in target.Attributes.Keys)
            {
                if (!fields.Contains(field))
                    return false;
            }

            return target.Attributes.Count != 0;
        }

        private static void EndQualificationWrite(IPluginExecutionContext context)
        {
            context.SharedVariables.Remove(QualificationScopeKey);
            context.SharedVariables.Remove(QualificationMessageKey);
            context.SharedVariables.Remove(QualificationWriterKey);
            context.SharedVariables.Remove(QualificationBusinessUnitKey);
        }

        public static EntityReference CreateQualifiedOpportunity(PluginContext plugin, Entity opportunity, EntityReference businessUnit)
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out EntityReference lead) ||
                opportunity == null ||
                opportunity.LogicalName != CrmConstants.Tables.Opportunity ||
                businessUnit == null || businessUnit.LogicalName != CrmConstants.Tables.BusinessUnit ||
                businessUnit.Id == Guid.Empty ||
                !opportunity.Attributes.TryGetValue(Fields.ProcessId, out object process) ||
                !(process is Guid processId) || processId != Guid.Empty ||
                !SameReference(opportunity.GetAttributeValue<EntityReference>(Fields.OriginatingLead), lead) ||
                context.SharedVariables.Contains(QualifiedOpportunityKey))
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "Unauthorized Opportunity creation.",
                    context.CorrelationId);
            }

            CreateRequest request = new CreateRequest { Target = opportunity, RequestId = Guid.NewGuid() };
            BeginQualificationWrite(plugin, opportunity, CrmConstants.Messages.Create, context.InitiatingUserId, businessUnit.Id);

            try
            {
                // The request ID correlates traces. PL02 still requires the authorized server scope.
                TraceQualificationDispatchContext(plugin.Tracing, "issuing API", context);
                plugin.Tracing?.Trace("EXT10 native Opportunity Create requestId={0:D}. CorrelationId: {1}",
                    request.RequestId, context.CorrelationId);
                CreateResponse response = (CreateResponse)CallerAuthorization.GetInitiatingUserService(plugin).Execute(request);
                Guid opportunityId = response.id;

                if (opportunityId != opportunity.Id)
                {
                    throw CrmExeption.Create(
                        "CRM006",
                        "The created Opportunity identity is inconsistent.",
                        context.CorrelationId);
                }

                EntityReference result = new EntityReference(CrmConstants.Tables.Opportunity, opportunityId);

                context.SharedVariables.Add(QualifiedOpportunityKey, opportunityId);

                return result;
            }
            finally
            {
                EndQualificationWrite(context);
            }
        }

        public static void CreateQualificationBpf(PluginContext plugin, Entity instance, EntityReference opportunity,
            Guid writerId, IOrganizationService writerService)
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out _) ||
                instance == null ||
                instance.LogicalName != CrmConstants.Tables.OpportunityBpf ||
                writerService == null ||
                !TryReadQualifiedOpportunity(context, out EntityReference createdOpportunity) ||
                !SameReference(createdOpportunity, opportunity) ||
                !SameReference(instance.GetAttributeValue<EntityReference>(CrmConstants.Fields.BpfOpportunity), opportunity) ||
                writerId == context.InitiatingUserId ||
                writerId != CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Unauthorized BPF creation.",
                    context.CorrelationId);
            }

            BeginQualificationWrite(plugin, instance, CrmConstants.Messages.Create, writerId);

            try
            {
                plugin.Tracing?.Trace("EXT10 dispatching BPF Create with the configured Internal Writer service. Table={0}; correlation={1}.",
                    instance.LogicalName, context.CorrelationId);
                Guid createdId = writerService.Create(instance);

                if (createdId != instance.Id)
                {
                    throw CrmExeption.Create(
                        "CRM006",
                        "The BPF instance identity is inconsistent.",
                        context.CorrelationId);
                }
            }
            catch (FaultException<OrganizationServiceFault> error)
            {
                TraceBpfFault(plugin, writerId, error.Detail, "EXT10", CrmConstants.Messages.Create);
                throw;
            }
            finally
            {
                EndQualificationWrite(context);
            }
        }

        private static void TraceBpfFault(PluginContext plugin, Guid writerId, OrganizationServiceFault fault, string api, string operation)
        {
            for (int level = 0; fault != null && level < 8; level++, fault = fault.InnerFault)
            {
                plugin.Tracing?.Trace("{0} BPF {1} SDK fault. Code={2} (0x{2:X8}); SDK activity={3}; inner level={4}; correlation={5}.",
                    api, operation, fault.ErrorCode, fault.ActivityId, level, plugin.Context.CorrelationId);

                if (fault.ErrorCode != -2147220960) // Dataverse PrivilegeDenied
                    continue;

                string message = fault.Message ?? string.Empty;
                if (message.Length > 4096)
                    message = message.Substring(0, 4096);

                string privilege = ReadBpfFaultField(fault, message, @"\bis missing\s+['""]?(?<value>prv[A-Za-z0-9_]+)['""]?\s+privilege\b",
                    @"prv[A-Za-z0-9_]+", "PrivilegeName", "MissingPrivilege");
                string table = ReadBpfFaultField(fault, message,
                    @"(?:\bfor entity\s+['""]?(?<value>[A-Za-z][A-Za-z0-9_]*)|\bon\s+['""]?(?<value>[A-Za-z][A-Za-z0-9_]*)['""]?\s+entity\b)",
                    @"[A-Za-z][A-Za-z0-9_]*", "EntityLogicalName", "EntityName");
                string objectType = ReadBpfFaultField(fault, message, @"\bOTC\s*=\s*(?<value>[0-9]+)", @"[0-9]+", "ObjectTypeCode", "OTC");
                string rawPrincipal = ReadBpfFaultField(fault, message,
                    @"\bPrincipal\s+(?:(?:user|team)\s*\(\s*Id\s*=\s*|with\s+ID\s+)(?<value>[0-9a-f-]{36})",
                    @"[0-9a-f-]{36}", "PrincipalId", "PrincipalUserId");

                Guid.TryParseExact(rawPrincipal, "D", out Guid principal);
                string principalKind = principal == Guid.Empty ? "not supplied" :
                    principal == writerId ? "configured Internal Writer" :
                    principal == plugin.Context.InitiatingUserId ? "initiating caller" :
                    principal == plugin.Context.UserId ? "API execution user" : "another principal";

                plugin.Tracing?.Trace("{0} BPF missing privilege={1}; checked principal={2}; affected table={3}; OTC={4}; SDK activity={5}; correlation={6}.",
                    api, privilege, principalKind, table, objectType, fault.ActivityId, plugin.Context.CorrelationId);

                // The client can receive plug-in trace annotations. Keep raw principal IDs in existing server telemetry.
                if (principal == Guid.Empty)
                    continue;

                try
                {
                    plugin.Telemetry?.LogWarning("{Api} BPF {Operation} privilege denied. Privilege={Privilege}; Principal={Principal}; " +
                        "ConfiguredWriter={Writer}; AffectedTable={Table}; ObjectType={ObjectType}; ErrorCode={ErrorCode}; " +
                        "InnerLevel={InnerLevel}; Activity={Activity}; Correlation={Correlation}.",
                        api, operation, privilege, principal, writerId, table, objectType,
                        fault.ErrorCode, level, fault.ActivityId, plugin.Context.CorrelationId);
                }
                catch (Exception telemetryError)
                {
                    plugin.Tracing?.Trace("{0} BPF server telemetry unavailable. Type={1}; correlation={2}.",
                        api, telemetryError.GetType().Name, plugin.Context.CorrelationId);
                }
            }
        }

        private static string ReadBpfFaultField(OrganizationServiceFault fault, string message, string messagePattern,
            string valuePattern, params string[] keys)
        {
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            foreach (string key in keys)
            {
                if (fault.ErrorDetails == null || !fault.ErrorDetails.TryGetValue(key, out object value))
                    continue;

                string candidate = value is Guid id ? id.ToString("D") :
                    value is int number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : value as string;
                if (candidate != null && candidate.Length <= 128 && Regex.IsMatch(candidate, @"\A" + valuePattern + @"\z", options))
                    return candidate;
            }

            string parsed = Regex.Match(message, messagePattern, options).Groups["value"].Value;
            return parsed.Length > 0 && parsed.Length <= 128 ? parsed : "not supplied";
        }

        public static void CompleteLeadQualification(PluginContext plugin, Entity update, EntityReference businessUnit)
        {
            IPluginExecutionContext context = plugin.Context;

            if (!IsQualificationRoot(context, out EntityReference lead) ||
                update == null ||
                update.LogicalName != CrmConstants.Tables.Lead ||
                update.Id != lead.Id ||
                string.IsNullOrWhiteSpace(update.RowVersion) ||
                !TryReadQualifiedOpportunity(context, out EntityReference opportunity) ||
                !SameReference(update.GetAttributeValue<EntityReference>(CrmConstants.Fields.Opportunity), opportunity) ||
                update.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode)?.Value != CrmConstants.RecordState.Inactive ||
                update.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StatusCode)?.Value != CrmConstants.LeadStatus.Qualified)
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "Unauthorized Lead qualification update.",
                    context.CorrelationId);
            }

            string expectedRowVersion = TransactionCoordinator.NormalizeRowVersion(
                context.InputParameters[CrmConstants.Parameters.ExpectedRowVersion] as string, context.CorrelationId);
            if (!string.Equals(update.RowVersion, expectedRowVersion, StringComparison.Ordinal))
                throw CrmExeption.Create("CRM021", "The Lead qualification RowVersion does not match the original request.", context.CorrelationId);

            Entity savedOpportunity = plugin.Service.Retrieve(
                opportunity.LogicalName,
                opportunity.Id,
                new ColumnSet(
                    CrmConstants.Fields.OriginatingLead,
                    CrmConstants.Fields.Account,
                    CrmConstants.Fields.PrimaryContact,
                    Fields.OwningBusinessUnit));

            if (!SameReference(savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.OriginatingLead), lead) ||
                !SameReference(savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.Account), update.GetAttributeValue<EntityReference>(CrmConstants.Fields.Account)) ||
                !SameReference(savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.PrimaryContact), update.GetAttributeValue<EntityReference>(CrmConstants.Fields.Contact)) ||
                !SameReference(savedOpportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit), businessUnit))
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "The qualification result links or ownership scope are inconsistent.",
                    context.CorrelationId);
            }

            UpdateRequest request = new UpdateRequest
            {
                Target = update,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            };

            BeginQualificationWrite(plugin, update, CrmConstants.Messages.Update, context.InitiatingUserId);

            try
            {
                Entity expected = DeserializeScopePayload((string)context.SharedVariables[QualificationScopeKey]);
                IOrganizationService caller = CallerAuthorization.GetInitiatingUserService(plugin);
                caller.Execute(request);

                Entity result = caller.Retrieve(lead.LogicalName, lead.Id, new ColumnSet(QualificationLeadFields.ToArray()));
                if (!SameReference(result.ToEntityReference(), lead) ||
                    !MatchesProtectedPayload(context, plugin.Tracing, CopyProtectedBusinessPayload(result), expected))
                    throw CrmExeption.Create("CRM005", "The saved Lead does not match the expected qualification result.", context.CorrelationId);

                plugin.Tracing?.Trace("EXT10 verified Lead qualification postcondition before commit. CorrelationId: {0}", context.CorrelationId);
            }
            finally
            {
                EndQualificationWrite(context);
                context.SharedVariables.Remove(QualifiedOpportunityKey);
            }
        }

        private static bool TryReadQualifiedOpportunity(IPluginExecutionContext context, out EntityReference opportunity)
        {
            opportunity = null;
            if (!context.SharedVariables.TryGetValue(QualifiedOpportunityKey, out object marker) ||
                !(marker is Guid opportunityId) || opportunityId == Guid.Empty)
                return false;

            opportunity = new EntityReference(CrmConstants.Tables.Opportunity, opportunityId);
            return true;
        }

        private static bool ValidateQualificationOpportunityEchoes(IPluginExecutionContext context, ITracingService tracing,
            Entity target, Guid businessUnitId)
        {
            if (target.Attributes.TryGetValue(Fields.OwningBusinessUnit, out object echoedUnit))
            {
                if (!SameReference(echoedUnit as EntityReference,
                        new EntityReference(CrmConstants.Tables.BusinessUnit, businessUnitId)))
                    return DenyProtectedWrite(context, tracing, "EXT10 Opportunity Create owningbusinessunit differs from the verified owner BU");

                target.Attributes.Remove(Fields.OwningBusinessUnit);
            }

            if (!TryNormalizeTimeZoneRuleVersionEcho(target))
                return DenyProtectedWrite(context, tracing, "EXT10 Opportunity Create timezoneruleversionnumber has an invalid type or range");

            if (!target.Attributes.TryGetValue(Fields.ProcessId, out object process) ||
                !(process is Guid processId) || processId != Guid.Empty)
                return DenyProtectedWrite(context, tracing, "EXT10 Opportunity Create did not retain explicit BPF suppression (processid: " +
                    (process is Guid ? "nonempty Guid" :
                     target.Contains(Fields.ProcessId) ? DescribeValue(process) : "absent") + ")");
            return true;
        }

        private static bool ValidateQualificationLeadEcho(IPluginExecutionContext context, ITracingService tracing, Entity payload)
        {
            return TryNormalizeTimeZoneRuleVersionEcho(payload) ||
                DenyProtectedWrite(context, tracing, "EXT10 Lead Update timezoneruleversionnumber has an invalid type or range");
        }

        internal static bool TryNormalizeTimeZoneRuleVersionEcho(Entity payload)
        {
            if (!payload.Attributes.TryGetValue(Fields.TimeZoneRuleVersionNumber, out object echo))
                return true;

            // Match the exported Int32 range. Keep the field outside the business allowlist.
            if (!(echo is int version) || version < -1)
                return false;

            payload.Attributes.Remove(Fields.TimeZoneRuleVersionNumber);
            return true;
        }

        private static bool IsAuthorizedQualificationWrite(IPluginExecutionContext context,
            IPluginExecutionContext root, ITracingService tracing)
        {
            if (!IsQualificationRoot(root, out EntityReference lead))
                return DenyProtectedWrite(context, tracing, "EXT10 root has no valid bound Lead");

            if (!TryReadScopePayload(context, root, tracing, QualificationScopeKey, out Entity authorizedPayload))
                return false;

            if (!root.SharedVariables.TryGetValue(QualificationWriterKey, out object writer) || !(writer is Guid writerId) ||
                writerId == Guid.Empty)
                return DenyProtectedWrite(context, tracing, "EXT10 root writer marker missing or invalid: " + DescribeValue(writer));

            if (!root.SharedVariables.TryGetValue(QualificationMessageKey, out object operation) || !(operation is string message))
                return DenyProtectedWrite(context, tracing, "EXT10 root message marker missing or type mismatch: " + DescribeValue(operation));

            if (writerId != context.UserId)
                return DenyProtectedWrite(context, tracing, "EXT10 executing user does not match the scoped writer");

            if (message != context.MessageName)
                return DenyProtectedWrite(context, tracing, "EXT10 message does not match the scoped operation");

            if (!context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) || !(input is Entity target))
                return DenyProtectedWrite(context, tracing, "EXT10 Target missing or type mismatch: " + DescribeValue(input));

            if (target.Id == Guid.Empty || target.Id != authorizedPayload.Id ||
                (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != target.Id))
                return DenyProtectedWrite(context, tracing, "EXT10 Target record identity does not match the scope");

            if (target.LogicalName != authorizedPayload.LogicalName || target.LogicalName != context.PrimaryEntityName)
                return DenyProtectedWrite(context, tracing, "EXT10 Target table does not match scoped table " + authorizedPayload.LogicalName);

            if (!HasQualificationFields(authorizedPayload, message))
                return DenyProtectedWrite(context, tracing, "EXT10 scope has invalid authored fields: " + DescribeFields(authorizedPayload));

            target = CopyProtectedBusinessPayload(target);
            if (target.LogicalName == CrmConstants.Tables.Opportunity)
            {
                if (writerId != root.InitiatingUserId)
                    return DenyProtectedWrite(context, tracing, "EXT10 Opportunity Create requires the initiating user");

                if (!target.Attributes.TryGetValue(Fields.OriginatingLead, out object origin) ||
                    !SameReference(origin as EntityReference, lead))
                    return DenyProtectedWrite(context, tracing, "EXT10 Opportunity Originating Lead does not match the bound Lead");

                if (!root.SharedVariables.TryGetValue(QualificationBusinessUnitKey, out object authorizedUnit) ||
                    !(authorizedUnit is Guid businessUnitId) || businessUnitId == Guid.Empty)
                    return DenyProtectedWrite(context, tracing, "EXT10 Opportunity Create scope has no verified owner business unit");

                if (!ValidateQualificationOpportunityEchoes(context, tracing, target, businessUnitId))
                    return false;
            }
            else if (target.LogicalName == CrmConstants.Tables.Lead)
            {
                if (writerId != root.InitiatingUserId || target.Id != lead.Id)
                    return DenyProtectedWrite(context, tracing, "EXT10 Lead completion caller or bound Lead mismatch");

                if (!TryReadQualifiedOpportunity(root, out EntityReference createdOpportunity) ||
                    !authorizedPayload.Attributes.TryGetValue(Fields.Opportunity, out object result) ||
                    !SameReference(result as EntityReference, createdOpportunity))
                    return DenyProtectedWrite(context, tracing, "EXT10 Lead completion scope does not match the verified Opportunity");

                if (!ValidateQualificationLeadEcho(context, tracing, target))
                    return false;
            }
            else if (target.LogicalName == CrmConstants.Tables.OpportunityBpf)
            {
                if (writerId == root.InitiatingUserId)
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF Create requires the scoped internal writer");

                if (!TryReadQualifiedOpportunity(root, out EntityReference createdOpportunity))
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF Create has no verified newly created Opportunity");

                if (!target.Attributes.TryGetValue(Fields.BpfOpportunity, out object parent) ||
                    !SameReference(parent as EntityReference, createdOpportunity))
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF parent differs from the newly created Opportunity");
            }

            if (!MatchesProtectedPayload(context, tracing, target, authorizedPayload,
                    allowSubset: target.LogicalName == CrmConstants.Tables.Lead))
                return false;

            if (!HasQualificationFields(target, message, allowLeadSubset: true))
                return DenyProtectedWrite(context, tracing, "EXT10 Target has no valid operation-specific field set");

            tracing?.Trace("PL02 accepted scoped EXT10 {0} {1}. CorrelationId: {2}",
                context.MessageName, context.PrimaryEntityName, context.CorrelationId);
            return true;
        }
    }
}