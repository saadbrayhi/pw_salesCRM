using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.CustomApi;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Security
{
    internal static partial class ProtectedOperationScope
    {
        private const string BpfStageStartedOn = "activestagestartedon";
        private static readonly string[] TransitionBpfTimeZoneFields =
        {
            Fields.TimeZoneRuleVersionNumber, "utcconversiontimezonecode"
        };

        private static bool IsNativeTransitionBpfAncestor(IPluginExecutionContext child, IPluginExecutionContext root)
        {
            IPluginExecutionContext wrapper = child.ParentContext;
            return IsSynchronousMainOperation(root) && root.MessageName == CrmConstants.CustomApis.TransitionOpportunity &&
                child.MessageName == CrmConstants.Messages.Update && child.PrimaryEntityName == Tables.OpportunityBpf &&
                wrapper != null && wrapper != root && wrapper.ParentContext == root &&
                IsSynchronousMainOperation(wrapper) && wrapper.MessageName == child.MessageName &&
                wrapper.PrimaryEntityName == child.PrimaryEntityName && wrapper.UserId == child.UserId &&
                SharesTransactionIdentity(child, wrapper) && SharesTransactionIdentity(child, root);
        }

        private static bool IsAuthorizedNativeTransitionWrite(PluginContext plugin, IPluginExecutionContext root)
        {
            IPluginExecutionContext context = plugin.Context;
            ITracingService tracing = plugin.Tracing;
            if (context.MessageName != CrmConstants.Messages.Update ||
                !context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) ||
                !(input is Entity target) || target.Id == Guid.Empty || target.LogicalName != context.PrimaryEntityName ||
                (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != target.Id))
                return DenyProtectedWrite(context, tracing, "EXT11 expects a native Update with a matching Target");

            bool bpf = target.LogicalName == Tables.OpportunityBpf;
            TransitionData data = TransitionData.Read(root);
            if ((bpf && data.Command != "Advance") ||
                (!bpf && !SameReference(target.ToEntityReference(), data.Opportunity)))
                return DenyProtectedWrite(context, tracing, "EXT11 Target does not match the bound Opportunity and command");

            if (!TryAuthorizeTransitionDispatch(plugin, root, data, bpf, out Guid caller))
                return false;

            Entity opportunity = OpportunityCommand.RetrieveOpen(plugin, data.Opportunity, caller, TransitionOpportunity.ValidationFields);
            Entity actual = CopyProtectedBusinessPayload(target);
            if (actual.Contains(Fields.CommandSequence))
            {
                if (bpf)
                    return DenyProtectedWrite(context, tracing, "EXT11 sequence is permitted only on the bound Opportunity");
                return IsAuthorizedTransitionLatch(context, data, opportunity, actual, tracing);
            }

            if (!HasNativeOpportunityLatch(opportunity, data.ExpectedRowVersion, caller))
                return DenyProtectedWrite(context, tracing, "EXT11 saved parent version, sequence or last writer does not corroborate dispatch");

            if (bpf)
                return IsAuthorizedTransitionBpf(plugin, opportunity, data, target, actual);

            if (actual.Contains(Fields.StateCode) || actual.Contains(Fields.StatusCode))
                return IsAuthorizedTransitionOutcome(plugin, data, opportunity, actual);

            bool closing = data.Command != "Advance";
            Entity expected = closing
                ? TransitionOpportunity.BuildCloseUpdate(plugin, data, opportunity)
                : TransitionOpportunity.BuildAdvanceUpdate(plugin, data, opportunity);
            if (closing && !TryNormalizeTimeZoneRuleVersionEcho(actual))
                return DenyProtectedWrite(context, tracing, "EXT11 closing Update timezoneruleversionnumber has an invalid type or range");
            if (!MatchesProtectedPayload(context, tracing, actual, expected))
                return false;

            DateTime progressOn = DateTime.UtcNow;
            target[Fields.LastProgressOn] = progressOn;
            if (closing)
                target.Attributes.Remove(Fields.TimeZoneRuleVersionNumber);
            else
                target[Fields.StageEnteredOn] = progressOn;

            tracing?.Trace("PL02 accepted EXT11 commercial {0} Update. CorrelationId: {1}", data.Command, context.CorrelationId);
            return true;
        }

        private static bool TryAuthorizeTransitionDispatch(PluginContext plugin, IPluginExecutionContext root,
            TransitionData data, bool bpf, out Guid salesCaller)
        {
            IPluginExecutionContext context = plugin.Context;
            ITracingService tracing = plugin.Tracing;
            salesCaller = Guid.Empty;
            if (!IsSynchronousMainOperation(root) || root.MessageName != CrmConstants.CustomApis.TransitionOpportunity ||
                root.PrimaryEntityName != Tables.Opportunity || !SharesTransactionIdentity(context, root) ||
                (root.PrimaryEntityId != Guid.Empty && root.PrimaryEntityId != data.Opportunity.Id))
                return DenyProtectedWrite(context, tracing, "EXT11 API ancestry or bound Opportunity does not match");

            TraceTransitionDispatchContext(tracing, "receiving API ancestor", root);
            TraceTransitionDispatchContext(tracing, "receiving child", context);
            if (context.ParentContext != root)
                TraceTransitionDispatchContext(tracing, "receiving native wrapper", context.ParentContext);

            Guid expectedWriter = bpf
                ? CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId)
                : context.InitiatingUserId;
            bool recover = bpf && context.InitiatingUserId == expectedWriter;
            salesCaller = recover ? root.UserId : context.InitiatingUserId;
            tracing?.Trace("PL02 EXT11 dispatch identity. Bpf={0}; WriterMatches={1}; CallerMatchesAncestor={2}; AttributionRequired={3}; correlation={4}.",
                bpf, context.UserId == expectedWriter, root.UserId == salesCaller, recover, context.CorrelationId);

            if (context.UserId != expectedWriter || salesCaller == Guid.Empty || root.UserId != salesCaller ||
                (bpf && salesCaller == expectedWriter) ||
                (recover && !IsNativeTransitionBpfAncestor(context, root)))
                return DenyProtectedWrite(context, tracing, "EXT11 executing writer or original sales caller does not match");

            CallerAuthorization.RejectTechnicalSalesCaller(plugin, salesCaller);
            IOrganizationService registrationReader = bpf && !recover
                ? CallerAuthorization.GetSalesCallerService(plugin, salesCaller)
                : plugin.Service;
            if (!IsRegisteredMainOperation(registrationReader, root, typeof(TransitionOpportunity), requireExclusive: true))
                return DenyProtectedWrite(context, tracing, "EXT11 does not originate from the exclusive registered MainOperation");

            if (recover)
            {
                // In the impersonated pipeline the Writer corroborates the bound stage write
                // before the guard opens a service attributed to the ancestor's sales user.
                Entity saved = plugin.Service.Retrieve(Tables.Opportunity, data.Opportunity.Id,
                    new ColumnSet(Fields.Stage, Fields.CommandSequence, "modifiedby"));
                int stage = saved.GetAttributeValue<OptionSetValue>(Fields.Stage)?.Value ?? -1;
                if (!SameReference(saved.ToEntityReference(), data.Opportunity) ||
                    !HasNativeOpportunityLatch(saved, data.ExpectedRowVersion, salesCaller) || stage <= CrmConstants.OpportunityStage.Qualify)
                    return DenyProtectedWrite(context, tracing, "EXT11 BPF cannot corroborate the original sales caller from the prior stage write");
            }

            return true;
        }

        private static bool IsAuthorizedTransitionLatch(IPluginExecutionContext context, TransitionData data,
            Entity opportunity, Entity actual, ITracingService tracing)
        {
            if (!MatchesNativeOpportunityLatch(context, opportunity, actual, data.ExpectedRowVersion))
                return DenyProtectedWrite(context, tracing, "EXT11 latch is not the exact conditional sequence update");

            tracing?.Trace("PL02 accepted EXT11 conditional parent sequence Update. CorrelationId: {0}", context.CorrelationId);
            return true;
        }

        private static bool MatchesNativeOpportunityLatch(IPluginExecutionContext context, Entity opportunity, Entity actual, string version)
        {
            TransactionCoordinator.ValidateRowVersion(opportunity, version, context.CorrelationId);
            int? sequence = opportunity.GetAttributeValue<int?>(Fields.CommandSequence);
            return sequence.HasValue && sequence.Value >= 0 && sequence.Value < int.MaxValue &&
                IsSequenceOnlyUpdate(actual) && actual.GetAttributeValue<int>(Fields.CommandSequence) == sequence.Value + 1 &&
                MatchesNativeConcurrency(context, actual, version) &&
                (context.ParentContext.MessageName != CrmConstants.Messages.Update ||
                 MatchesNativeConcurrency(context.ParentContext,
                    context.ParentContext.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object issued) ? issued as Entity : null,
                    version));
        }

        private static bool MatchesNativeConcurrency(IPluginExecutionContext context, Entity target, string version)
        {
            // The trusted handler sends IfRowVersionMatches even when the native projection
            // omits its SDK parameters. Any concurrency metadata that survives must agree.
            if (context.InputParameters.TryGetValue(nameof(Microsoft.Xrm.Sdk.Messages.UpdateRequest.ConcurrencyBehavior), out object behavior) &&
                !Equals(behavior, ConcurrencyBehavior.IfRowVersionMatches) &&
                !Equals(behavior, (int)ConcurrencyBehavior.IfRowVersionMatches))
                return false;

            return string.IsNullOrEmpty(target?.RowVersion) || target.RowVersion == version;
        }

        private static bool HasNativeOpportunityLatch(Entity opportunity, string originalRowVersion, Guid caller)
        {
            // These persisted values corroborate the write. The exclusive signed handler's
            // dispatch order is what binds the successful latch to this invocation.
            return !string.IsNullOrWhiteSpace(opportunity.RowVersion) && opportunity.RowVersion != originalRowVersion &&
                opportunity.GetAttributeValue<int?>(Fields.CommandSequence) > 0 &&
                SameReference(opportunity.GetAttributeValue<EntityReference>("modifiedby"), new EntityReference(Tables.SystemUser, caller));
        }

        private static bool IsAuthorizedTransitionBpf(PluginContext plugin, Entity opportunity, TransitionData data, Entity target, Entity actual)
        {
            IPluginExecutionContext context = plugin.Context;
            Entity previous = EntitySnapshotHelper.RequirePreImage(context);
            int next = TransitionOpportunity.ReadStage(opportunity, context.CorrelationId);
            DateTime? stageEntered = opportunity.GetAttributeValue<DateTime?>(Fields.StageEnteredOn);
            if (next <= CrmConstants.OpportunityStage.Qualify ||
                data.ResolveAdvanceStage(next - 1, context.CorrelationId, plugin.Tracing) != next ||
                opportunity.GetAttributeValue<int?>(Fields.Probability) != OpportunityRules.GetProbability(next, context.CorrelationId) ||
                stageEntered.GetValueOrDefault() == default(DateTime) ||
                stageEntered != opportunity.GetAttributeValue<DateTime?>(Fields.LastProgressOn) ||
                previous.Id != actual.Id || previous.LogicalName != Tables.OpportunityBpf ||
                !SameReference(previous.GetAttributeValue<EntityReference>(Fields.BpfOpportunity), data.Opportunity))
                return DenyProtectedWrite(context, plugin.Tracing, "EXT11 BPF is not bound to the saved advanced stage and process instance");

            if (!ValidateTransitionBpfEchoes(context, plugin.Tracing, target, actual))
                return false;

            Entity expected = OpportunityProcessService.BuildAdvanceUpdate(plugin, plugin.Service, opportunity.Id, next - 1, next);
            if (expected.Id != actual.Id || !MatchesProtectedPayload(context, plugin.Tracing, actual, expected))
                return DenyProtectedWrite(context, plugin.Tracing, "EXT11 BPF Target does not match the adjacent stage and path");

            // The stage timestamp is writable. Use the timestamp of the verified Opportunity stage write.
            if (target.Contains(BpfStageStartedOn))
                target[BpfStageStartedOn] = stageEntered.Value;
            foreach (string field in TransitionBpfTimeZoneFields)
                target.Attributes.Remove(field);

            plugin.Tracing?.Trace("PL02 accepted EXT11 BPF Update. CorrelationId: {0}", context.CorrelationId);
            return true;
        }

        private static bool ValidateTransitionBpfEchoes(IPluginExecutionContext context, ITracingService tracing, Entity target, Entity actual)
        {
            // The read-only audit attributes are excluded from the business payload comparison.
            // Their shape is validated here. Writer attribution comes from the verified execution context.
            if (target.Attributes.TryGetValue("modifiedby", out object modifiedBy) && !IsBpfAuditUser(modifiedBy))
                return DenyProtectedWrite(context, tracing, "EXT11 BPF modifiedby echo is invalid");
            if (target.Attributes.TryGetValue("modifiedon", out object modifiedOn) &&
                (!(modifiedOn is DateTime auditTime) || auditTime == default(DateTime)))
                return DenyProtectedWrite(context, tracing, "EXT11 BPF modifiedon echo is invalid");
            if (target.Attributes.TryGetValue("modifiedonbehalfby", out object delegateUser) &&
                delegateUser != null && !IsBpfAuditUser(delegateUser))
                return DenyProtectedWrite(context, tracing, "EXT11 BPF modifiedonbehalfby echo is invalid");

            if (actual.Attributes.TryGetValue(BpfStageStartedOn, out object startedOn))
            {
                if (!(startedOn is DateTime time) || time == default(DateTime))
                    return DenyProtectedWrite(context, tracing, "EXT11 BPF stage-start timestamp echo is invalid");
                actual.Attributes.Remove(BpfStageStartedOn);
            }

            // The internal timezone attributes are writable in DEV and are outside the command's field allowlist.
            foreach (string field in TransitionBpfTimeZoneFields)
            {
                if (!actual.Attributes.TryGetValue(field, out object value))
                    continue;

                if (!(value is int code) || code < -1)
                    return DenyProtectedWrite(context, tracing, "EXT11 BPF internal timezone metadata is invalid: " + field);

                actual.Attributes.Remove(field);
            }

            return true;
        }

        private static bool IsBpfAuditUser(object value) =>
            value is EntityReference user && user.LogicalName == Tables.SystemUser && user.Id != Guid.Empty;

        internal static bool IsAuthorizedTransitionStateCallback(PluginContext plugin)
        {
            IPluginExecutionContext context = plugin.Context;
            ITracingService tracing = plugin.Tracing;
            TraceParent(tracing, "EXT11 lifecycle parent", context, context.ParentContext);
            if (context.Stage != CrmConstants.Pipeline.PreOperation || context.Mode != CrmConstants.Pipeline.Synchronous ||
                !context.IsInTransaction || !TryReadTransitionStateRequest(context, out Entity actual))
                return DenyProtectedWrite(context, tracing, "EXT11 lifecycle callback has no valid Opportunity state Target");

            IPluginExecutionContext root = context.ParentContext;
            if (root != null && IsLegacyStateOperation(root.MessageName))
            {
                if (!IsSynchronousMainOperation(root) || !SharesTransactionIdentity(context, root) || root.UserId != context.UserId ||
                    !TryReadTransitionStateRequest(root, out Entity wrapped) ||
                    !SameReference(wrapped.ToEntityReference(), actual.ToEntityReference()) ||
                    !MatchesProtectedPayload(context, tracing, wrapped, actual))
                    return DenyProtectedWrite(context, tracing, "EXT11 lifecycle state wrapper does not match the callback");

                root = root.ParentContext;
            }

            if (root?.MessageName == CrmConstants.Messages.Update)
            {
                if (!IsSynchronousMainOperation(root) || !SharesTransactionIdentity(context, root) || root.UserId != context.UserId ||
                    root.PrimaryEntityName != Tables.Opportunity ||
                    (root.PrimaryEntityId != Guid.Empty && root.PrimaryEntityId != actual.Id) ||
                    !root.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object target) || !(target is Entity row) ||
                    !SameReference(row.ToEntityReference(), actual.ToEntityReference()) ||
                    !MatchesProtectedPayload(context, tracing, CopyProtectedBusinessPayload(row), actual))
                    return DenyProtectedWrite(context, tracing, "EXT11 lifecycle Update does not match the callback");

                root = root.ParentContext;
            }

            if (root?.MessageName != CrmConstants.CustomApis.TransitionOpportunity)
                return DenyProtectedWrite(context, tracing, "EXT11 lifecycle callback has no recognized API dispatch");

            TransitionData data = TransitionData.Read(root);
            if (data.Command == "Advance" || !SameReference(data.Opportunity, actual.ToEntityReference()) ||
                !TryAuthorizeTransitionDispatch(plugin, root, data, false, out Guid caller))
                return DenyProtectedWrite(context, tracing, "EXT11 lifecycle callback is outside the bound closure command");

            Entity opportunity = OpportunityCommand.RetrieveOpen(plugin, data.Opportunity, caller, TransitionOpportunity.ValidationFields);
            if (!HasNativeOpportunityLatch(opportunity, data.ExpectedRowVersion, caller))
                return DenyProtectedWrite(context, tracing, "EXT11 lifecycle callback lacks corroborating saved parent coordination");

            return IsAuthorizedTransitionOutcome(plugin, data, opportunity, actual);
        }

        private static bool TryReadTransitionStateRequest(IPluginExecutionContext context, out Entity outcome)
        {
            outcome = null;
            if (!IsLegacyStateOperation(context.MessageName) || context.PrimaryEntityName != Tables.Opportunity ||
                !context.InputParameters.TryGetValue("EntityMoniker", out object moniker) ||
                !(moniker is EntityReference reference) || reference.LogicalName != Tables.Opportunity || reference.Id == Guid.Empty ||
                (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != reference.Id) ||
                !context.InputParameters.TryGetValue("State", out object state) || !(state is OptionSetValue) ||
                !context.InputParameters.TryGetValue("Status", out object status) || !(status is OptionSetValue))
                return false;

            outcome = new Entity(Tables.Opportunity, reference.Id) { [Fields.StateCode] = state, [Fields.StatusCode] = status };
            return true;
        }

        private static bool IsAuthorizedTransitionOutcome(PluginContext plugin, TransitionData data, Entity opportunity, Entity actual)
        {
            IPluginExecutionContext context = plugin.Context;
            if (data.Command == "Advance" ||
                !MatchesProtectedPayload(context, plugin.Tracing, actual, TransitionOpportunity.BuildOutcome(data)))
                return DenyProtectedWrite(context, plugin.Tracing, "EXT11 lifecycle state or status does not match the requested outcome");

            Entity commercial = TransitionOpportunity.BuildCloseUpdate(plugin, data, opportunity);
            Entity saved = plugin.Service.Retrieve(Tables.Opportunity, opportunity.Id, new ColumnSet(commercial.Attributes.Keys.ToArray()));
            if (!SameReference(saved.ToEntityReference(), data.Opportunity) || !MatchesSavedTransitionValues(saved, commercial) ||
                !opportunity.Contains(Fields.LastProgressOn))
                return DenyProtectedWrite(context, plugin.Tracing, "EXT11 saved commercial closure fields do not match this outcome");

            plugin.Tracing?.Trace("PL02 accepted EXT11 {0} lifecycle {1}. CorrelationId: {2}",
                data.Command, context.MessageName, context.CorrelationId);
            return true;
        }

        private static bool MatchesSavedTransitionValues(Entity saved, Entity expected)
        {
            return expected.Attributes.All(attribute =>
                saved.Attributes.TryGetValue(attribute.Key, out object value) && SameValue(value, attribute.Value));
        }

        internal static void VerifyTransitionResult(PluginContext plugin, TransitionData data, Entity commercial,
            int stage, int status, int sequence, DateTime earliestProgress)
        {
            bool advance = data.Command == "Advance";
            var columns = new ColumnSet(commercial.Attributes.Keys.ToArray());
            columns.AddColumns(Fields.Stage, Fields.StateCode, Fields.StatusCode, Fields.CommandSequence, Fields.LastProgressOn);
            if (advance)
                columns.AddColumn(Fields.StageEnteredOn);

            Entity saved = plugin.Service.Retrieve(Tables.Opportunity, data.Opportunity.Id, columns);
            DateTime? progress = saved.GetAttributeValue<DateTime?>(Fields.LastProgressOn);
            if (!SameReference(saved.ToEntityReference(), data.Opportunity) || !MatchesSavedTransitionValues(saved, commercial) ||
                saved.GetAttributeValue<int?>(Fields.CommandSequence) != sequence ||
                saved.GetAttributeValue<OptionSetValue>(Fields.Stage)?.Value != stage ||
                saved.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value != status ||
                saved.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value !=
                    (advance ? CrmConstants.RecordState.Active : CrmConstants.RecordState.Inactive) ||
                !progress.HasValue || progress.Value < earliestProgress ||
                (advance && saved.GetAttributeValue<DateTime?>(Fields.StageEnteredOn) != progress))
                throw CrmExeption.Create("CRM006", "The saved Opportunity transition could not be verified.", plugin.Context.CorrelationId);

            plugin.Tracing?.Trace("EXT11 verified the Opportunity transaction result. CorrelationId: {0}", plugin.Context.CorrelationId);
        }

        private static void TraceTransitionDispatchContext(ITracingService tracing, string role, IPluginExecutionContext context)
        {
            EntityReference extension = context.OwningExtension;
            tracing?.Trace("EXT11 dispatch at {0}. Message={1}; stage={2}; mode={3}; transaction={4}; extensionTable={5}; extensionId={6}; correlation={7}.",
                role, context.MessageName, context.Stage, context.Mode, context.IsInTransaction,
                extension?.LogicalName ?? "(absent)", extension?.Id.ToString("D") ?? "(absent)", context.CorrelationId);
        }
    }
}
