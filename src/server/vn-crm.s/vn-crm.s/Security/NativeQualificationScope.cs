using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.CustomApi;
using vn_crm.s.Infrastructure;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Security
{
    internal static partial class ProtectedOperationScope
    {
        internal static bool IsLegacyStateOperation(string message)
        {
            return message == CrmConstants.Messages.SetState || message == CrmConstants.Messages.SetStateDynamicEntity;
        }

        internal static bool IsAuthorizedQualificationStateCallback(PluginContext plugin)
        {
            IPluginExecutionContext context = plugin.Context;
            ITracingService tracing = plugin.Tracing;
            context.InputParameters.TryGetValue("EntityMoniker", out object moniker);
            context.InputParameters.TryGetValue("State", out object state);
            context.InputParameters.TryGetValue("Status", out object status);
            tracing?.Trace("PL02 lifecycle request {0} {1}. Transaction={2}; MonikerType={3}; StateType={4}; StatusType={5}; correlation={6}.",
                context.MessageName, context.PrimaryEntityName, context.IsInTransaction,
                DescribeValue(moniker), DescribeValue(state), DescribeValue(status), context.CorrelationId);

            IPluginExecutionContext update = context.ParentContext;
            for (int i = 0; i < 4 && update != null; i++, update = update.ParentContext)
                TraceParent(tracing, "lifecycle ancestor " + (i + 1), context, update);

            if (!IsLegacyStateOperation(context.MessageName) || context.Stage != CrmConstants.Pipeline.PreOperation ||
                context.Mode != CrmConstants.Pipeline.Synchronous || !context.IsInTransaction ||
                context.PrimaryEntityName != Tables.Lead || context.UserId == Guid.Empty ||
                context.UserId != context.InitiatingUserId || !TryReadQualifiedStateRequest(context, out EntityReference lead))
                return DenyProtectedWrite(context, tracing, "only a transactional EXT10 Lead qualification callback can proceed");

            update = context.ParentContext;
            if (context.MessageName == CrmConstants.Messages.SetStateDynamicEntity &&
                update?.MessageName == CrmConstants.CustomApis.QualifyLead)
            {
                if (!IsMatchingQualificationCallbackRoot(context, update, lead) || update.PrimaryEntityName != Tables.Lead)
                    return DenyProtectedWrite(context, tracing, "direct lifecycle callback is not bound to the caller's qualification");

                if (!IsAuthorizedNativeQualificationWrite(plugin, update, tracing))
                    return false;

                tracing?.Trace("PL02 accepted verified EXT10 lifecycle callback {0} via direct API parent. CorrelationId: {1}",
                    context.MessageName, context.CorrelationId);
                return true;
            }

            // A native state frame can only be transparent if it carries the same exact operation.
            if (update != null && IsLegacyStateOperation(update.MessageName) &&
                IsSynchronousMainOperation(update) && SharesTransactionIdentity(context, update) &&
                update.UserId == context.UserId && TryReadQualifiedStateRequest(update, out EntityReference wrappedLead) &&
                SameReference(wrappedLead, lead))
                update = update.ParentContext;

            if (!IsSynchronousMainOperation(update) || !SharesTransactionIdentity(context, update) ||
                update.UserId != context.UserId || update.MessageName != CrmConstants.Messages.Update ||
                update.PrimaryEntityName != Tables.Lead || (update.PrimaryEntityId != Guid.Empty && update.PrimaryEntityId != lead.Id) ||
                !update.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) ||
                !(input is Entity target) || !SameReference(target.ToEntityReference(), lead) ||
                !target.Attributes.TryGetValue(Fields.StateCode, out object updateState) ||
                !target.Attributes.TryGetValue(Fields.StatusCode, out object updateStatus) ||
                !IsQualifiedState(updateState, updateStatus))
                return DenyProtectedWrite(context, tracing, "lifecycle request has no matching native Lead Update");

            tracing?.Trace("PL02 matched Lead lifecycle Update. TargetFields={0}; RowVersionPresent={1}; correlation={2}.",
                DescribeFields(target), !string.IsNullOrWhiteSpace(target.RowVersion), context.CorrelationId);

            IPluginExecutionContext root = update.ParentContext;
            if (!IsMatchingQualificationCallbackRoot(context, root, lead))
                return DenyProtectedWrite(context, tracing, "lifecycle Update is not bound to the verified qualification root");

            // Validate the Update's complete business evidence again. A legacy message is
            // never an independent state change or a replacement for the issuer's conditional Update.
            if (!IsAuthorizedNativeQualificationWrite(plugin, root, tracing, update))
                return false;

            tracing?.Trace("PL02 accepted verified EXT10 lifecycle callback {0}. CorrelationId: {1}",
                context.MessageName, context.CorrelationId);
            return true;
        }

        private static bool IsMatchingQualificationCallbackRoot(IPluginExecutionContext context, IPluginExecutionContext root, EntityReference lead)
        {
            return SharesTransactionIdentity(context, root) && IsQualificationRoot(root, out EntityReference boundLead) &&
                   root.UserId == context.UserId && SameReference(boundLead, lead) &&
                   (root.PrimaryEntityId == Guid.Empty || root.PrimaryEntityId == lead.Id);
        }

        private static bool TryReadQualifiedStateRequest(IPluginExecutionContext context, out EntityReference lead)
        {
            lead = null;
            if (context.PrimaryEntityName != Tables.Lead ||
                !context.InputParameters.TryGetValue("EntityMoniker", out object value) ||
                !(value is EntityReference moniker) || moniker.LogicalName != Tables.Lead || moniker.Id == Guid.Empty ||
                (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != moniker.Id) ||
                !context.InputParameters.TryGetValue("State", out object state) ||
                !context.InputParameters.TryGetValue("Status", out object status) ||
                !IsQualifiedState(state, status))
                return false;

            lead = moniker;
            return true;
        }

        private static bool IsQualifiedState(object state, object status)
        {
            return state is OptionSetValue stateChoice && stateChoice.Value == CrmConstants.RecordState.Inactive &&
                   status is OptionSetValue statusChoice && statusChoice.Value == CrmConstants.LeadStatus.Qualified;
        }

        private static bool IsAuthorizedNativeQualificationWrite(PluginContext plugin, IPluginExecutionContext root,
            ITracingService tracing, IPluginExecutionContext updateDispatch = null)
        {
            IPluginExecutionContext context = updateDispatch ?? plugin.Context;
            if ((!IsValidRoot(root) && !IsNativeBpfQualificationAncestor(context, root)) ||
                !TryReadQualificationBinding(root, out EntityReference lead))
                return DenyProtectedWrite(context, tracing, "EXT10 native dispatch has an invalid root");

            bool directLifecycle = context.MessageName == CrmConstants.Messages.SetStateDynamicEntity && context.ParentContext == root;
            Entity target = null;
            if (directLifecycle)
            {
                if (!TryReadQualifiedStateRequest(context, out EntityReference moniker) || !SameReference(moniker, lead))
                    return DenyProtectedWrite(context, tracing, "EXT10 lifecycle request does not match the bound Lead");
            }
            else if (!context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) ||
                (target = input as Entity) == null || target.Id == Guid.Empty ||
                target.LogicalName != context.PrimaryEntityName ||
                (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != target.Id))
                return DenyProtectedWrite(context, tracing, "EXT10 native dispatch has an invalid Target");

            bool opportunityCreate = context.MessageName == CrmConstants.Messages.Create && context.PrimaryEntityName == Tables.Opportunity;
            bool bpfCreate = context.MessageName == CrmConstants.Messages.Create && context.PrimaryEntityName == Tables.OpportunityBpf;
            bool leadCompletion = directLifecycle ||
                (context.MessageName == CrmConstants.Messages.Update && context.PrimaryEntityName == Tables.Lead);
            if (!opportunityCreate && !bpfCreate && !leadCompletion)
                return DenyProtectedWrite(context, tracing, "EXT10 native dispatch does not support this operation");

            Guid writerId = bpfCreate
                ? CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId)
                : context.InitiatingUserId;
            if (bpfCreate)
                tracing?.Trace("PL02 EXT10 BPF execution identity. WriterMatches={0}; ExecutingUserIsInitiator={1}; AncestorUserIsInitiator={2}; AncestorUserMatchesWriter={3}; correlation={4}.",
                    context.UserId == writerId, context.UserId == context.InitiatingUserId,
                    root.UserId == root.InitiatingUserId, root.UserId == writerId, context.CorrelationId);

            if (context.UserId != writerId)
                return DenyProtectedWrite(context, tracing, "EXT10 native dispatch has the wrong executing user");

            bool requiresCallerRecovery = bpfCreate && context.InitiatingUserId == writerId;
            Guid salesCallerId = requiresCallerRecovery ? root.UserId : context.InitiatingUserId;
            if (requiresCallerRecovery && (!IsNativeBpfQualificationAncestor(context, root) ||
                salesCallerId == Guid.Empty || salesCallerId == writerId))
                return DenyProtectedWrite(context, tracing, "EXT10 BPF has no distinct sales caller in the verified ancestor shape");

            CallerAuthorization.RejectTechnicalSalesCaller(plugin, salesCallerId);

            IOrganizationService evidenceService = requiresCallerRecovery
                ? plugin.Service
                : CallerAuthorization.GetSalesCallerService(plugin, salesCallerId);
            if (!IsRegisteredMainOperation(evidenceService, root, typeof(QualifyLead), requireExclusive: directLifecycle))
                return DenyProtectedWrite(context, tracing, "EXT10 MainOperation registration does not match the approved handler");

            QualificationData.ReadCustomerSelection(root.InputParameters, root.CorrelationId, null,
                out Guid? selectedAccountId, out Guid? selectedContactId);
            QualificationData data = QualificationData.ReadFirstAttempt(root, lead, selectedAccountId, selectedContactId);
            EntityReference opportunity = new EntityReference(Tables.Opportunity, data.GetCreatedRecordId(root, Tables.Opportunity));

            if (requiresCallerRecovery)
            {
                // The executing Writer may read proof of the prior Create. Bind it to this
                // invocation before opening a service as the sales user from the ancestor.
                if (target.Id != data.GetCreatedRecordId(root, Tables.OpportunityBpf) ||
                    !SameReference(target.GetAttributeValue<EntityReference>(Fields.BpfOpportunity), opportunity))
                    return DenyProtectedWrite(context, tracing, "EXT10 recovered-caller BPF identity or Opportunity does not match the invocation");

                Entity created = evidenceService.Retrieve(opportunity.LogicalName, opportunity.Id,
                    new ColumnSet("createdby", Fields.OriginatingLead));
                EntityReference creator = created.GetAttributeValue<EntityReference>("createdby");
                bool sourceMatches = SameReference(created.ToEntityReference(), opportunity) &&
                    SameReference(created.GetAttributeValue<EntityReference>(Fields.OriginatingLead), lead);
                bool creatorMatches = SameReference(creator, new EntityReference(Tables.SystemUser, salesCallerId));
                tracing?.Trace("PL02 EXT10 BPF sales caller proof. OpportunityMatches={0}; CreatorPresent={1}; CreatorMatchesAncestor={2}; correlation={3}.",
                    sourceMatches, creator != null, creatorMatches, context.CorrelationId);
                if (!sourceMatches || !creatorMatches)
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF Opportunity creator does not corroborate the sales caller");
            }

            IOrganizationService caller = requiresCallerRecovery
                ? CallerAuthorization.GetSalesCallerService(plugin, salesCallerId)
                : evidenceService;

            Entity savedLead = QualifyLead.RetrieveLead(caller, lead.Id);
            QualifyLead.AuthorizeQualification(plugin, savedLead, salesCallerId);

            // The signed API sends a single conditional Lead Update. A split native dispatch may
            // already have applied its other fields, so keep the CAS on the SDK request itself.
            data.ValidateFirstAttemptLead(savedLead, root.CorrelationId, validateRowVersion: !leadCompletion);
            EntityReference owner = QualifyLead.ValidateLeadOwner(plugin, caller, savedLead);
            EntityReference businessUnit = savedLead.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);
            EntityReference currency = QualifyLead.RetrieveBaseCurrency(plugin, caller);
            QualifyLead.ValidateLeadCurrency(plugin, savedLead, currency);

            EntityReference account = new EntityReference(Tables.Account, selectedAccountId ?? data.GetCreatedRecordId(root, Tables.Account));
            EntityReference contact = new EntityReference(Tables.Contact, selectedContactId ?? data.GetCreatedRecordId(root, Tables.Contact));
            ValidateQualificationCustomers(plugin, caller, account, contact, owner, businessUnit, currency,
                !selectedAccountId.HasValue, !selectedContactId.HasValue, salesCallerId);

            Entity actual = directLifecycle ? null : CopyProtectedBusinessPayload(target);
            Entity expected;
            Entity canonicalBpfFields = null;
            if (opportunityCreate)
            {
                expected = data.BuildOpportunity(savedLead, account, contact, owner, currency, root.CorrelationId);
                expected.Id = opportunity.Id;
                if (!ValidateQualificationOpportunityEchoes(context, tracing, actual, businessUnit.Id))
                    return false;
            }
            else
            {
                Entity created = ReadQualificationOpportunity(caller, opportunity, lead, account, contact, owner, businessUnit, currency,
                    root.CorrelationId);
                CallerAuthorization.RequireRecordAccess(plugin, opportunity, AccessRights.ReadAccess | AccessRights.WriteAccess, salesCallerId);
                Guid bpfId = data.GetCreatedRecordId(root, Tables.OpportunityBpf);
                if (bpfCreate)
                {
                    IOrganizationService writer = OpportunityProcessService.GetInternalWriterService(plugin, writerId, salesCallerId);
                    Entity stage = OpportunityProcessService.ReadInitialStage(plugin, writer, out Entity process);
                    expected = OpportunityProcessService.BuildInitialInstance(opportunity, bpfId, stage.Id);
                    canonicalBpfFields = new Entity(target.LogicalName, target.Id);
                    if (!ValidateInitialBpfEchoes(context, tracing, actual, process,
                            created.GetAttributeValue<DateTime>(Fields.StageEnteredOn), canonicalBpfFields))
                        return false;
                }
                else
                {
                    Entity bpf = caller.Retrieve(Tables.OpportunityBpf, bpfId, new ColumnSet(Fields.BpfOpportunity));
                    if (!SameReference(bpf.ToEntityReference(), new EntityReference(Tables.OpportunityBpf, bpfId)) ||
                        !SameReference(bpf.GetAttributeValue<EntityReference>(Fields.BpfOpportunity), opportunity) ||
                        (!directLifecycle && !string.IsNullOrWhiteSpace(target.RowVersion) &&
                         !string.Equals(target.RowVersion, data.ExpectedRowVersion, StringComparison.Ordinal)))
                        return DenyProtectedWrite(context, tracing, "EXT10 Lead completion has an invalid BPF or RowVersion");

                    // The verified exclusive handler only changes Lead state through its conditional Update.
                    if (directLifecycle)
                        return true;

                    expected = data.BuildQualifiedLeadUpdate(account, contact, opportunity,
                        created.GetAttributeValue<DateTime>(Fields.StageEnteredOn));
                }
            }

            if (leadCompletion && !ValidateQualificationLeadEcho(context, tracing, actual))
                return false;

            if (actual.Id != expected.Id)
                return DenyProtectedWrite(context, tracing, "EXT10 native Target record does not match the expected record");

            if (!HasQualificationFields(actual, context.MessageName, allowLeadSubset: leadCompletion))
                return DenyProtectedWrite(context, tracing, "EXT10 native Target has invalid operation fields: " + DescribeFields(actual));

            if (!MatchesProtectedPayload(context, tracing, actual, expected, allowSubset: leadCompletion))
                return false;

            // Apply only server-derived values and only once all authorization checks pass.
            if (canonicalBpfFields != null)
                foreach (var attribute in canonicalBpfFields.Attributes)
                    target[attribute.Key] = attribute.Value;

            if (updateDispatch == null)
                tracing?.Trace("PL02 accepted verified native EXT10 {0} {1}. CorrelationId: {2}",
                    context.MessageName, context.PrimaryEntityName, context.CorrelationId);
            return true;
        }

        private static bool ValidateInitialBpfEchoes(IPluginExecutionContext context, ITracingService tracing,
            Entity actual, Entity process, DateTime stageEnteredOn, Entity canonical)
        {
            // The broker adds these columns to the explicit three-field BPF Create.
            // Bind relationships and lifecycle fields to the verified process and transaction.
            if (actual.Attributes.TryGetValue("organizationid", out object organization))
            {
                if (!SameReference(organization as EntityReference,
                        new EntityReference(Tables.Organization, context.OrganizationId)))
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF organization differs from the verified organization");
                actual.Attributes.Remove("organizationid");
            }
            if (actual.Attributes.TryGetValue(Fields.ProcessId, out object processReference))
            {
                if (!SameReference(processReference as EntityReference, process.ToEntityReference()))
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF process differs from the active process definition");
                actual.Attributes.Remove(Fields.ProcessId);
            }
            if (actual.Attributes.TryGetValue(Fields.StateCode, out object state))
            {
                if (!(state is OptionSetValue choice) || choice.Value != CrmConstants.RecordState.Active)
                    return DenyProtectedWrite(context, tracing, "EXT10 initial BPF must be Active");
                actual.Attributes.Remove(Fields.StateCode);
            }
            if (actual.Attributes.TryGetValue(Fields.StatusCode, out object status))
            {
                if (!(status is OptionSetValue statusChoice) || statusChoice.Value != 1)
                    return DenyProtectedWrite(context, tracing, "EXT10 initial BPF must have Active status reason");
                actual.Attributes.Remove(Fields.StatusCode);
            }

            // The exported integer columns are internal timezone metadata.
            foreach (string field in new[] { Fields.TimeZoneRuleVersionNumber, "utcconversiontimezonecode" })
            {
                if (!actual.Attributes.TryGetValue(field, out object value))
                    continue;
                if (!(value is int code) || code < -1)
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF internal timezone metadata is invalid: " + field);
                actual.Attributes.Remove(field);
            }

            // Name and stage-start timestamp are writable platform defaults. Never trust
            // their incoming values: use the independently resolved process name and
            // the newly created Opportunity's server-owned initial stage timestamp.
            if (actual.Attributes.TryGetValue("bpf_name", out object name))
            {
                string expectedName = process.GetAttributeValue<string>("name");
                if (!(name is string receivedName) || receivedName.Length > 100 ||
                    string.IsNullOrWhiteSpace(expectedName) || expectedName.Length > 100)
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF instance name is invalid");
                canonical["bpf_name"] = expectedName;
                actual.Attributes.Remove("bpf_name");
            }
            if (actual.Attributes.TryGetValue("activestagestartedon", out object startedOn))
            {
                if (!(startedOn is DateTime time) || time == default(DateTime) ||
                    stageEnteredOn == default(DateTime))
                    return DenyProtectedWrite(context, tracing, "EXT10 BPF stage-start timestamp is invalid");
                canonical["activestagestartedon"] = stageEnteredOn;
                actual.Attributes.Remove("activestagestartedon");
            }
            return true;
        }

        private static bool IsRegisteredMainOperation(IOrganizationService caller, IPluginExecutionContext root, Type handlerType, bool requireExclusive)
        {
            EntityReference extension = root.OwningExtension;
            if (extension == null || extension.LogicalName != "sdkmessageprocessingstep" || extension.Id == Guid.Empty)
                return false;

            Entity step = caller.Retrieve(extension.LogicalName, extension.Id,
                new ColumnSet("stage", "mode", "statecode", "eventhandler", "sdkmessageid", "impersonatinguserid"));
            EntityReference handler = step.GetAttributeValue<EntityReference>("eventhandler");
            EntityReference message = step.GetAttributeValue<EntityReference>("sdkmessageid");
            EntityReference impersonatingUser = step.GetAttributeValue<EntityReference>("impersonatinguserid");
            if (step.Id != extension.Id || step.GetAttributeValue<OptionSetValue>("stage")?.Value != CrmConstants.Pipeline.MainOperation ||
                step.GetAttributeValue<OptionSetValue>("mode")?.Value != CrmConstants.Pipeline.Synchronous ||
                step.GetAttributeValue<OptionSetValue>("statecode")?.Value != CrmConstants.RecordState.Active ||
                (impersonatingUser != null && impersonatingUser.Id != Guid.Empty) ||
                handler?.LogicalName != "plugintype" || handler.Id == Guid.Empty ||
                message?.LogicalName != "sdkmessage" || message.Id == Guid.Empty)
                return false;

            Entity registeredMessage = caller.Retrieve(message.LogicalName, message.Id, new ColumnSet("name"));
            Entity registeredHandler = caller.Retrieve(handler.LogicalName, handler.Id, new ColumnSet("typename", "pluginassemblyid"));
            EntityReference assembly = registeredHandler.GetAttributeValue<EntityReference>("pluginassemblyid");
            if (registeredMessage.GetAttributeValue<string>("name") != root.MessageName ||
                registeredHandler.GetAttributeValue<string>("typename") != handlerType.FullName ||
                assembly?.LogicalName != "pluginassembly" || assembly.Id == Guid.Empty)
                return false;

            Entity registeredAssembly = caller.Retrieve(assembly.LogicalName, assembly.Id, new ColumnSet("name", "version", "publickeytoken"));
            var current = handlerType.Assembly.GetName();
            byte[] token = current.GetPublicKeyToken();
            bool approvedHandler = token != null && token.Length != 0 && registeredAssembly.GetAttributeValue<string>("name") == current.Name &&
                registeredAssembly.GetAttributeValue<string>("version") == current.Version.ToString() &&
                string.Equals(registeredAssembly.GetAttributeValue<string>("publickeytoken"),
                    BitConverter.ToString(token).Replace("-", ""), StringComparison.OrdinalIgnoreCase);
            if (!approvedHandler || !requireExclusive)
                return approvedHandler;

            // The export disallows custom steps. Check for competing active handlers at runtime
            // through the step metadata already readable by sales roles.
            var competingSteps = new QueryExpression(extension.LogicalName)
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1
            };
            competingSteps.Criteria.AddCondition("sdkmessageid", ConditionOperator.Equal, message.Id);
            competingSteps.Criteria.AddCondition("sdkmessageprocessingstepid", ConditionOperator.NotEqual, extension.Id);
            competingSteps.Criteria.AddCondition("statecode", ConditionOperator.Equal, CrmConstants.RecordState.Active);
            return caller.RetrieveMultiple(competingSteps).Entities.Count == 0;
        }

        private static void ValidateQualificationCustomers(PluginContext plugin, IOrganizationService caller,
            EntityReference account, EntityReference contact, EntityReference owner, EntityReference businessUnit,
            EntityReference currency, bool newAccount, bool newContact, Guid salesCallerId)
        {
            const AccessRights rights = AccessRights.ReadAccess | AccessRights.AppendToAccess;
            CallerAuthorization.RequireRecordAccess(plugin, account, rights, salesCallerId);
            CallerAuthorization.RequireRecordAccess(plugin, contact, rights, salesCallerId);
            Entity savedAccount = caller.Retrieve(account.LogicalName, account.Id,
                new ColumnSet(Fields.StateCode, Fields.OwnerId, Fields.OwningBusinessUnit, Fields.TransactionCurrencyId, Fields.NativePrimaryContact));
            Entity savedContact = caller.Retrieve(contact.LogicalName, contact.Id,
                new ColumnSet(Fields.StateCode, Fields.OwnerId, Fields.OwningBusinessUnit, Fields.NativeParentCustomer));
            QualifyLead.RequireActiveCustomer(plugin, savedAccount);
            QualifyLead.RequireActiveCustomer(plugin, savedContact);

            if (!SameReference(savedContact.GetAttributeValue<EntityReference>(Fields.NativeParentCustomer), account))
                throw CrmExeption.Create("CRM004", "The selected Contact must belong to the selected Account.", plugin.Context.CorrelationId);

            if ((newAccount && (!HasQualificationOwner(savedAccount, owner, businessUnit) ||
                                !SameReference(savedAccount.GetAttributeValue<EntityReference>(Fields.TransactionCurrencyId), currency) ||
                                !SameReference(savedAccount.GetAttributeValue<EntityReference>(Fields.NativePrimaryContact), contact))) ||
                (newContact && !HasQualificationOwner(savedContact, owner, businessUnit)))
                throw CrmExeption.Create("CRM006", "The newly created customer links or ownership are inconsistent.", plugin.Context.CorrelationId);
        }

        private static bool HasQualificationOwner(Entity row, EntityReference owner, EntityReference businessUnit)
        {
            return SameReference(row.GetAttributeValue<EntityReference>(Fields.OwnerId), owner) &&
                SameReference(row.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit), businessUnit);
        }

        private static Entity ReadQualificationOpportunity(IOrganizationService caller, EntityReference opportunity, EntityReference lead,
            EntityReference account, EntityReference contact, EntityReference owner, EntityReference businessUnit,
            EntityReference currency, Guid correlationId)
        {
            Entity row = caller.Retrieve(opportunity.LogicalName, opportunity.Id,
                new ColumnSet(Fields.OriginatingLead, Fields.Account, Fields.PrimaryContact, Fields.OwnerId, Fields.OwningBusinessUnit,
                    Fields.TransactionCurrencyId, Fields.Stage, Fields.StateCode, Fields.StatusCode, Fields.StageEnteredOn));
            if (!SameReference(row.GetAttributeValue<EntityReference>(Fields.OriginatingLead), lead) ||
                !SameReference(row.GetAttributeValue<EntityReference>(Fields.Account), account) ||
                !SameReference(row.GetAttributeValue<EntityReference>(Fields.PrimaryContact), contact) ||
                !HasQualificationOwner(row, owner, businessUnit) ||
                !SameReference(row.GetAttributeValue<EntityReference>(Fields.TransactionCurrencyId), currency) ||
                row.GetAttributeValue<OptionSetValue>(Fields.Stage)?.Value != CrmConstants.OpportunityStage.Qualify ||
                row.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value != CrmConstants.RecordState.Active ||
                row.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value != CrmConstants.OpportunityStatus.Open ||
                row.GetAttributeValue<DateTime>(Fields.StageEnteredOn) == default(DateTime))
                throw CrmExeption.Create("CRM006", "The qualification Opportunity does not match the verified result.", correlationId);

            return row;
        }

        private static void StampInitialProgress(Entity target)
        {
            if (target.Contains(Fields.StageEnteredOn) || target.Contains(Fields.LastProgressOn))
                return;

            DateTime now = DateTime.UtcNow;
            target[Fields.StageEnteredOn] = now;
            target[Fields.LastProgressOn] = now;
        }
    }
}
