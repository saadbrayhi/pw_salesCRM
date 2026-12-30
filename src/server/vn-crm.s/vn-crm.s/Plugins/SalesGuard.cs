using System;
using System.Collections.Generic;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;
using vn_crm.s.Security;


namespace vn_crm.s.Plugins
{
    public sealed class SalesGuard : IPlugin
    {
        private static readonly HashSet<string> OrdinaryOpportunityFields =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                CrmConstants.Fields.Name,
                CrmConstants.Fields.Need,
                CrmConstants.Fields.DecisionMaker,
                CrmConstants.Fields.ProposalSummary,
                CrmConstants.Fields.ExpectedCloseDate,
                CrmConstants.Fields.Budget,
                CrmConstants.Fields.BuyingTargetDate,
                CrmConstants.Fields.NextStep,
                CrmConstants.Fields.NextFollowUpDate
            };
        private static readonly HashSet<string> LeadConversionFields =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                CrmConstants.Fields.Account,
                CrmConstants.Fields.Contact,
                CrmConstants.Fields.Opportunity,
                CrmConstants.Fields.QualifiedOn,
                CrmConstants.Fields.DisqualifiedOn
            };
        private static readonly HashSet<string> OrdinaryLeadFields =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                CrmConstants.Fields.Name,
                CrmConstants.Fields.FirstName,
                CrmConstants.Fields.LastName,
                CrmConstants.Fields.CompanyName,
                CrmConstants.Fields.Email,
                CrmConstants.Fields.Phone,
                CrmConstants.Fields.Source,
                CrmConstants.Fields.Rating,
                CrmConstants.Fields.Need,
                CrmConstants.Fields.NextStep,
                CrmConstants.Fields.Budget,
                CrmConstants.Fields.BuyingTargetDate,
                CrmConstants.Fields.NextFollowUpDate,
                CrmConstants.Fields.DisqualificationReason,
                CrmConstants.Fields.DisqualificationComments,
                CrmConstants.Fields.DuplicateOf,
                CrmConstants.Fields.StateCode,
                CrmConstants.Fields.StatusCode
            };
        public void Execute(IServiceProvider serviceProvider)
        {
            PluginContext plugin = new PluginContext(serviceProvider);
            IPluginExecutionContext context = plugin.Context;

            if (context.Stage != CrmConstants.Pipeline.PreOperation || context.Mode != CrmConstants.Pipeline.Synchronous)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid SalesGuard registration.",
                    context.CorrelationId);
            }
            if (ProtectedOperationScope.IsLegacyStateOperation(context.MessageName))
            {
                if (context.PrimaryEntityName == CrmConstants.Tables.Lead)
                {
                    if (ProtectedOperationScope.TryMatchLeadDisqualificationCallback(context, plugin.Tracing, out EntityReference lead, out Entity innerTarget))
                    {
                        ValidateLeadDisqualificationCallback(plugin, lead, innerTarget);
                        return;
                    }
                    if (ProtectedOperationScope.IsAuthorizedQualificationStateCallback(plugin))
                        return;
                }

                if (context.PrimaryEntityName == CrmConstants.Tables.Opportunity &&
                    ProtectedOperationScope.IsAuthorizedTransitionStateCallback(plugin))
                    return;
            }

            if (context.MessageName == CrmConstants.Messages.Create ||
                context.MessageName == CrmConstants.Messages.Update ||
                context.MessageName == CrmConstants.Messages.Delete)
            {
                bool protectedTarget = context.PrimaryEntityName == CrmConstants.Tables.OpportunityBpf ||
                    context.PrimaryEntityName == CrmConstants.Tables.OpportunityLine ||
                    context.PrimaryEntityName == CrmConstants.Tables.ApprovalRequest ||
                    (context.PrimaryEntityName == CrmConstants.Tables.Opportunity &&
                     context.MessageName == CrmConstants.Messages.Create);

                // Depth selects diagnostics only. It never authorizes the write.
                ITracingService tracing = protectedTarget || context.Depth > 1 ? plugin.Tracing : null;
                if (ProtectedOperationScope.IsAuthorizedProtectedWrite(context, tracing, plugin))
                    return;
            }

            if (context.MessageName == CrmConstants.Messages.Associate ||
                context.MessageName == CrmConstants.Messages.Disassociate)
            {
                ValidateRelationshipOperation(context, plugin.Tracing);
                return;
            }

            switch (context.PrimaryEntityName)
            {
                case CrmConstants.Tables.Lead:
                    ValidateLeadOperation(plugin);
                    break;
                case CrmConstants.Tables.Opportunity:
                    ValidateOpportunityOperation(plugin);
                    break;
                case CrmConstants.Tables.OpportunityLine:
                    RejectProtectedWrite(context, "CRM010");
                    break;
                case CrmConstants.Tables.ApprovalRequest:
                    RejectProtectedWrite(context, "CRM013");
                    break;
                case CrmConstants.Tables.OpportunityBpf:
                    RejectProtectedWrite(context, "CRM006");
                    break;
            }
        }
        private static void ValidateLeadOperation(PluginContext plugin)
        {
            IPluginExecutionContext context = plugin.Context;
            switch (context.MessageName)
            {
                case CrmConstants.Messages.Create:
                    ValidateLeadCreate(plugin, RequireTarget(context));
                    break;
                case CrmConstants.Messages.Update:
                    ValidateLeadUpdate(plugin, RequireTarget(context));
                    break;
                default:
                    RejectProtectedWrite(context, "CRM005");
                    break;
            }
        }
        private static void ValidateOpenLeadFields(PluginContext plugin, Entity lead)
        {
            LeadRules.ValidateOpenFields(
                lead.GetAttributeValue<string>(CrmConstants.Fields.Name),
                lead.GetAttributeValue<string>(CrmConstants.Fields.LastName),
                lead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Source)?.Value,
                lead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Rating)?.Value,
                lead.GetAttributeValue<string>(CrmConstants.Fields.Email),
                lead.GetAttributeValue<string>(CrmConstants.Fields.Phone),
                lead.GetAttributeValue<DateTime?>(CrmConstants.Fields.NextFollowUpDate),
                lead.GetAttributeValue<Money>(CrmConstants.Fields.Budget)?.Value,
                plugin.Context.CorrelationId);
        }
        private static void ValidateOpportunityOperation(PluginContext plugin)
        {
            IPluginExecutionContext context = plugin.Context;

            if (context.MessageName == CrmConstants.Messages.Update)
            {
                CallerAuthorization.RejectTechnicalSalesCaller(plugin, includeExecutionUser: true);
                ValidateOpportunityUpdate(plugin, RequireTarget(context));
                return;
            }
            RejectProtectedWrite(context, "CRM006");
        }
        private static Entity RequireTarget(IPluginExecutionContext context)
        {
            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is Entity target))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The operation target is unavailable.",
                    context.CorrelationId);
            }
            return target;
        }
        private static void RejectProtectedWrite(IPluginExecutionContext context, string errorCode)
        {
            throw CrmExeption.Create(
                errorCode,
                "This operation requires an authorized CRM server command.",
                context.CorrelationId);
        }
        private static void ValidateLeadCreate(PluginContext plugin, Entity target)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            var rejectedFields = new List<string>();

            foreach (string attribute in target.Attributes.Keys)
            {
                if (LeadConversionFields.Contains(attribute) ||
                    (!OrdinaryLeadFields.Contains(attribute) &&
                     !EntitySnapshotHelper.IsSystemAuditField(attribute) &&
                     attribute != CrmConstants.Fields.OwnerId &&
                     attribute != CrmConstants.Fields.TransactionCurrencyId &&
                     attribute != CrmConstants.Fields.LeadId &&
                     attribute != CrmConstants.Fields.TimeZoneRuleVersionNumber &&
                     attribute != CrmConstants.Fields.OwningBusinessUnit))
                {
                    rejectedFields.Add(attribute);
                }
            }

            if (rejectedFields.Count > 0)
            {
                string fields = string.Join(", ", rejectedFields);
                plugin.Tracing.Trace("Lead Create rejected attributes: {0}", fields);

                throw CrmExeption.Create(
                    "CRM005",
                    "Lead creation cannot set fields: " + fields,
                    correlationId);
            }

            int state = target.GetAttributeValue<OptionSetValue>(
                CrmConstants.Fields.StateCode)?.Value ?? CrmConstants.RecordState.Active;
            int status = target.GetAttributeValue<OptionSetValue>(
                CrmConstants.Fields.StatusCode)?.Value ?? CrmConstants.LeadStatus.New;

            // BR01 / DM04: never create a Contacted, Qualified, Disqualified
            // or inactive Lead. Normalize the legacy Active default only.
            if (state != CrmConstants.RecordState.Active ||
                (status != CrmConstants.LeadStatus.New && !LeadRules.IsLegacyActiveStatus(state, status)))
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "A new Lead must start as Active/New.",
                    correlationId);
            }

            EntityReference owner = target.GetAttributeValue<EntityReference>(
                CrmConstants.Fields.OwnerId);

            if (owner != null &&
                (owner.LogicalName != CrmConstants.Tables.SystemUser ||
                 owner.Id != plugin.Context.InitiatingUserId))
            {
                RejectProtectedWrite(plugin.Context, "CRM018");
            }

            // An automatically supplied owning business unit must match
            // the initiating user's BU. Do not allow cross-BU creation.
            if (target.Contains(CrmConstants.Fields.OwningBusinessUnit))
            {
                Entity caller = CallerAuthorization.RetrieveEnabledCaller(plugin);
                EntityReference callerBU = caller.GetAttributeValue<EntityReference>(
                    CrmConstants.Fields.BusinessUnitId);
                EntityReference owningBU = target.GetAttributeValue<EntityReference>(
                    CrmConstants.Fields.OwningBusinessUnit);

                if (callerBU == null ||
                    owningBU == null ||
                    owningBU.LogicalName != CrmConstants.Tables.BusinessUnit ||
                    owningBU.Id != callerBU.Id)
                {
                    RejectProtectedWrite(plugin.Context, "CRM018");
                }
            }

            if (target.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Source) == null)
                target[CrmConstants.Fields.Source] = new OptionSetValue(CrmConstants.LeadSource.Referral);

            if (target.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Rating) == null)
                target[CrmConstants.Fields.Rating] = new OptionSetValue(CrmConstants.LeadRating.Warm);

            // Persist the BRD's canonical values, even if the form submitted
            // the platform's legacy default status reason.
            target[CrmConstants.Fields.StateCode] = new OptionSetValue(CrmConstants.RecordState.Active);
            target[CrmConstants.Fields.StatusCode] = new OptionSetValue(CrmConstants.LeadStatus.New);

            ValidateOpenLeadFields(plugin, target);
            ValidateBaseCurrency(plugin, target);
        }
        private static void ValidateLeadUpdate(PluginContext plugin, Entity target)
        {
            IPluginExecutionContext context = plugin.Context;
            Guid correlationId = context.CorrelationId;

            Entity previousRecord = EntitySnapshotHelper.RequirePreImage(context);
            Entity effectiveRecord = EntitySnapshotHelper.MergeAttributes(previousRecord, target);

            int previousState = RequireChoice(previousRecord, CrmConstants.Fields.StateCode, context);
            int previousStatus = RequireChoice(previousRecord, CrmConstants.Fields.StatusCode, context);

            bool legacyActive = LeadRules.IsLegacyActiveStatus(previousState, previousStatus);
            if (!legacyActive)
                LeadRules.ValidateOpenState(previousState, previousStatus, correlationId);

            int nextState = RequireChoice(effectiveRecord, CrmConstants.Fields.StateCode, context);
            if (target.Contains(CrmConstants.Fields.TimeZoneRuleVersionNumber))
            {
                // Explicit null clears a date. BR01 still requires a follow-up on the merged Open Lead.
                bool hasFollowUp = target.Attributes.TryGetValue(CrmConstants.Fields.NextFollowUpDate, out object followUp);
                bool hasBuyingTarget = target.Attributes.TryGetValue(CrmConstants.Fields.BuyingTargetDate, out object buying);
                if (legacyActive || nextState != CrmConstants.RecordState.Active || (!hasFollowUp && !hasBuyingTarget) ||
                    (followUp != null && !(followUp is DateTime)) || (buying != null && !(buying is DateTime)) ||
                    !ProtectedOperationScope.TryNormalizeTimeZoneRuleVersionEcho(target))
                    RejectProtectedWrite(context, "CRM005");
            }

            foreach (string attribute in target.Attributes.Keys)
            {
                if (attribute == CrmConstants.Fields.LeadId)
                {
                    if (!EntitySnapshotHelper.MatchesPrimaryIdEcho(context, target, previousRecord, CrmConstants.Fields.LeadId))
                        RejectProtectedWrite(context, "CRM005");
                    continue;
                }
                if (attribute == CrmConstants.Fields.OwnerId ||
                    attribute == CrmConstants.Fields.OwningBusinessUnit)
                {
                    RejectProtectedWrite(context, "CRM018");
                }

                if (!OrdinaryLeadFields.Contains(attribute) && !EntitySnapshotHelper.IsSystemAuditField(attribute))
                {
                    plugin.Tracing.Trace(
                        "Ordinary update rejected attribute: {0}",
                        attribute);

                    RejectProtectedWrite(context, "CRM005");
                }
            }

            target.Attributes.Remove(CrmConstants.Fields.LeadId);
            ValidateBaseCurrency(plugin, effectiveRecord);
            int nextStatus = RequireChoice(effectiveRecord, CrmConstants.Fields.StatusCode, context);

            // Legacy Active rows require an explicit correction before normal transitions.
            if (legacyActive)
            {
                LeadRules.ValidateLegacyNewDestination(nextState, nextStatus, correlationId);
                if (target.Id == Guid.Empty || target.Id != previousRecord.Id)
                    RejectProtectedWrite(context, "CRM005");

                CallerAuthorization.RequireRecordAccess(plugin, target.ToEntityReference(), AccessRights.WriteAccess);
                ValidateOpenLeadFields(plugin, effectiveRecord);
                return;
            }

            if (nextState == CrmConstants.RecordState.Active && nextStatus == CrmConstants.LeadStatus.New)
            {
                if (previousStatus != CrmConstants.LeadStatus.New)
                    RejectProtectedWrite(context, "CRM005");

                ValidateOpenLeadFields(plugin, effectiveRecord);
                return;
            }

            if (nextState == CrmConstants.RecordState.Active && nextStatus == CrmConstants.LeadStatus.Contacted)
            {
                ValidateOpenLeadFields(plugin, effectiveRecord);

                LeadRules.ValidateContacted(
                    effectiveRecord.GetAttributeValue<string>(CrmConstants.Fields.NextStep),
                    effectiveRecord.GetAttributeValue<DateTime?>(CrmConstants.Fields.NextFollowUpDate),
                    correlationId);

                return;
            }

            if (nextState == CrmConstants.RecordState.Inactive && nextStatus == CrmConstants.LeadStatus.Disqualified)
            {
                if (target.Id == Guid.Empty || target.Id != previousRecord.Id ||
                    target.LogicalName != CrmConstants.Tables.Lead || previousRecord.LogicalName != target.LogicalName ||
                    (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != target.Id))
                    RejectProtectedWrite(context, "CRM005");

                ValidateLeadDisqualification(plugin, effectiveRecord, previousState, previousStatus);
                target[CrmConstants.Fields.DisqualificationComments] =
                    effectiveRecord.GetAttributeValue<string>(CrmConstants.Fields.DisqualificationComments).Trim();
                target[CrmConstants.Fields.DisqualifiedOn] = DateTime.UtcNow;
                return;
            }

            RejectProtectedWrite(context, "CRM005");
        }

        private static void ValidateLeadDisqualificationCallback(PluginContext plugin, EntityReference lead, Entity innerTarget)
        {
            IPluginExecutionContext context = plugin.Context;
            // The native callback neither writes evidence fields nor trusts them from parent Targets.
            // Re-run BR07 against the saved, still-open record using the actual caller's service.
            plugin.Tracing.Trace("PL02 BR07 reading saved Lead under the initiating caller. CorrelationId: {0}", context.CorrelationId);
            Entity saved = CallerAuthorization.GetInitiatingUserService(plugin).Retrieve(lead.LogicalName, lead.Id,
                new ColumnSet(CrmConstants.Fields.StateCode, CrmConstants.Fields.StatusCode,
                    CrmConstants.Fields.DisqualificationReason, CrmConstants.Fields.DisqualificationComments,
                    CrmConstants.Fields.DuplicateOf, CrmConstants.Fields.TransactionCurrencyId,
                    CrmConstants.Fields.Budget, "vn_budget_base", "exchangerate",
                    CrmConstants.Fields.OwnerId, CrmConstants.Fields.OwningBusinessUnit));
            bool savedMatches = saved != null && saved.LogicalName == lead.LogicalName && saved.Id == lead.Id;
            plugin.Tracing.Trace("PL02 BR07 saved Lead check. Retrieved={0}; LeadMatches={1}. CorrelationId: {2}",
                saved != null, savedMatches, context.CorrelationId);
            if (!savedMatches)
                RejectProtectedWrite(context, "CRM005");

            saved.Attributes.TryGetValue(CrmConstants.Fields.StateCode, out object state);
            saved.Attributes.TryGetValue(CrmConstants.Fields.StatusCode, out object status);
            saved.Attributes.TryGetValue(CrmConstants.Fields.DisqualificationReason, out object reason);
            saved.Attributes.TryGetValue(CrmConstants.Fields.DisqualificationComments, out object comments);
            saved.Attributes.TryGetValue(CrmConstants.Fields.DuplicateOf, out object duplicate);
            plugin.Tracing.Trace("PL02 BR07 saved evidence. State={0}; Status={1}; ReasonType={2}; " +
                "CommentsNonblank={3}; DuplicateType={4}; CurrencyPresent={5}; OwnerPresent={6}; BUPresent={7}. CorrelationId: {8}",
                ProtectedOperationScope.DescribeLeadLifecycleChoice(state), ProtectedOperationScope.DescribeLeadLifecycleChoice(status),
                reason?.GetType().Name ?? "null", comments is string text && !string.IsNullOrWhiteSpace(text),
                duplicate?.GetType().Name ?? "null", saved.Contains(CrmConstants.Fields.TransactionCurrencyId),
                saved.Contains(CrmConstants.Fields.OwnerId), saved.Contains(CrmConstants.Fields.OwningBusinessUnit),
                context.CorrelationId);

            plugin.Tracing.Trace("PL02 BR07 checking caller identity. CorrelationId: {0}", context.CorrelationId);
            CallerAuthorization.RejectTechnicalSalesCaller(plugin, includeExecutionUser: true);
            plugin.Tracing.Trace("PL02 BR07 checking sales role and ownership scope. CorrelationId: {0}", context.CorrelationId);
            CallerAuthorization.RequireSalesRecordScope(plugin, saved,
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesRepRoleId),
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId),
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesAdministratorRoleId));
            plugin.Tracing.Trace("PL02 BR07 checking effective Lead Write access. CorrelationId: {0}", context.CorrelationId);
            CallerAuthorization.RequireRecordAccess(plugin, lead, AccessRights.WriteAccess);
            plugin.Tracing.Trace("PL02 BR07 validating saved currency. CorrelationId: {0}", context.CorrelationId);
            ValidateBaseCurrency(plugin, saved);
            plugin.Tracing.Trace("PL02 BR07 validating saved Open state, reason, comments and Duplicate link. CorrelationId: {0}",
                context.CorrelationId);
            ValidateLeadDisqualification(plugin, saved, RequireChoice(saved, CrmConstants.Fields.StateCode, context),
                RequireChoice(saved, CrmConstants.Fields.StatusCode, context), plugin.Tracing);
            if (!ProtectedOperationScope.MatchesLeadDisqualificationEchoes(context, plugin.Tracing, innerTarget, saved))
                RejectProtectedWrite(context, "CRM005");

            plugin.Tracing.Trace("PL02 accepted verified BR07 Lead disqualification callback. CorrelationId: {0}",
                context.CorrelationId);
        }

        private static void ValidateLeadDisqualification(PluginContext plugin, Entity effectiveRecord,
            int previousState, int previousStatus, ITracingService callbackTracing = null)
        {
            Guid correlationId = plugin.Context.CorrelationId;

            EntityReference duplicateOf =
                effectiveRecord.GetAttributeValue<EntityReference>(CrmConstants.Fields.DuplicateOf);

            LeadRules.ValidateDisqualification(
                previousState,
                previousStatus,
                effectiveRecord.Id,
                effectiveRecord.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.DisqualificationReason)?.Value,
                effectiveRecord.GetAttributeValue<string>(CrmConstants.Fields.DisqualificationComments),
                duplicateOf?.Id,
                correlationId);

            if (duplicateOf != null)
            {
                if (duplicateOf.LogicalName != CrmConstants.Tables.Lead)
                    RejectProtectedWrite(plugin.Context, "CRM001");

                callbackTracing?.Trace("PL02 BR07 checking Duplicate reference readability. CorrelationId: {0}", correlationId);
                plugin.ServiceFactory
                    .CreateOrganizationService(plugin.Context.InitiatingUserId)
                    .Retrieve(
                        CrmConstants.Tables.Lead,
                        duplicateOf.Id,
                        new ColumnSet(false));
            }

        }
        private static void ValidateOpportunityUpdate(PluginContext plugin, Entity target)
        {
            IPluginExecutionContext context = plugin.Context;
            Entity previousRecord = EntitySnapshotHelper.RequirePreImage(context);

            int state = RequireChoice(previousRecord, CrmConstants.Fields.StateCode, context);
            int status = RequireChoice(previousRecord, CrmConstants.Fields.StatusCode, context);

            if (state != CrmConstants.RecordState.Active || status != CrmConstants.OpportunityStatus.Open)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Closed Opportunities cannot be modified.",
                    context.CorrelationId);
            }

            // Dataverse can echo the timezone version during an ordinary date save.
            if (target.Contains(CrmConstants.Fields.TimeZoneRuleVersionNumber))
            {
                bool hasDate = target.Attributes.TryGetValue(CrmConstants.Fields.NextFollowUpDate, out object followUp) && followUp is DateTime ||
                    target.Attributes.TryGetValue(CrmConstants.Fields.ExpectedCloseDate, out object close) && close is DateTime ||
                    target.Attributes.TryGetValue(CrmConstants.Fields.BuyingTargetDate, out object buying) && buying is DateTime;
                if (!hasDate || !ProtectedOperationScope.TryNormalizeTimeZoneRuleVersionEcho(target))
                    RejectProtectedWrite(context, "CRM006");
            }

            foreach (string attribute in target.Attributes.Keys)
            {
                if (attribute == CrmConstants.Fields.OpportunityId)
                {
                    if (!EntitySnapshotHelper.MatchesPrimaryIdEcho(context, target, previousRecord, CrmConstants.Fields.OpportunityId))
                    {
                        plugin.Tracing.Trace("PL02 ordinary Opportunity update has an invalid primary ID echo. Type={0}. CorrelationId: {1}",
                            target[attribute]?.GetType().Name ?? "null", context.CorrelationId);
                        RejectProtectedWrite(context, "CRM006");
                    }
                    continue;
                }

                if (attribute == CrmConstants.Fields.OwnerId || attribute == CrmConstants.Fields.OwningBusinessUnit)
                    RejectProtectedWrite(context, "CRM018");

                if (!OrdinaryOpportunityFields.Contains(attribute) && !EntitySnapshotHelper.IsSystemAuditField(attribute))
                {
                    plugin.Tracing.Trace("Ordinary update rejected attribute: {0}", attribute);
                    RejectProtectedWrite(context, "CRM006");
                }
            }

            target.Attributes.Remove(CrmConstants.Fields.OpportunityId);
            Entity effectiveRecord = EntitySnapshotHelper.MergeAttributes(previousRecord, target);

            OpportunityRules.ValidateBudget(target.GetAttributeValue<Money>(CrmConstants.Fields.Budget)?.Value, context.CorrelationId);
            ValidateStageRequirements(plugin, effectiveRecord);
            ValidateBaseCurrency(plugin, effectiveRecord);

            if (HasBusinessProgress(previousRecord, target))
                target[CrmConstants.Fields.LastProgressOn] = DateTime.UtcNow;
        }

        private static void ValidateStageRequirements(PluginContext plugin, Entity opportunity)
        {
            IPluginExecutionContext context = plugin.Context;
            int stage = RequireChoice(opportunity, CrmConstants.Fields.Stage, context);
            RequireText(opportunity, CrmConstants.Fields.Name, "Opportunity Name", context);
            RequireText(opportunity, CrmConstants.Fields.NextStep, "Next Step", context);

            if (!opportunity.GetAttributeValue<DateTime?>(CrmConstants.Fields.ExpectedCloseDate).HasValue ||
                !opportunity.GetAttributeValue<DateTime?>(CrmConstants.Fields.NextFollowUpDate).HasValue)
            {
                RejectProtectedWrite(context, "CRM007");
            }

            switch (stage)
            {
                case CrmConstants.OpportunityStage.Qualify:
                    break;
                case CrmConstants.OpportunityStage.Develop:
                    RequireText(opportunity, CrmConstants.Fields.Need, "Business Need", context);
                    RequireText(opportunity, CrmConstants.Fields.DecisionMaker, "Decision Maker", context);
                    break;
                case CrmConstants.OpportunityStage.Propose:
                case CrmConstants.OpportunityStage.Close:
                    RequireText(opportunity, CrmConstants.Fields.Need, "Business Need", context);
                    RequireText(opportunity, CrmConstants.Fields.DecisionMaker, "Decision Maker", context);
                    RequireText(opportunity, CrmConstants.Fields.ProposalSummary, "Proposal Summary", context);
                    break;
                default:
                    RejectProtectedWrite(context, "CRM007");
                    break;
            }
        }

        private static bool HasBusinessProgress(Entity previousRecord, Entity target)
        {
            foreach (string attribute in target.Attributes.Keys)
            {
                if (!OrdinaryOpportunityFields.Contains(attribute) || attribute == CrmConstants.Fields.Name ||
                    attribute == CrmConstants.Fields.Budget || attribute == CrmConstants.Fields.BuyingTargetDate) continue;

                previousRecord.Attributes.TryGetValue(attribute, out object previousValue);
                target.Attributes.TryGetValue(attribute, out object submittedValue);
                if (!object.Equals(previousValue, submittedValue)) return true;
            }
            return false;
        }

        private static void ValidateRelationshipOperation(IPluginExecutionContext context, ITracingService tracing)
        {
            if (!context.InputParameters.Contains(CrmConstants.Parameters.Relationship) ||
                !(context.InputParameters[CrmConstants.Parameters.Relationship] is Relationship) ||
                !context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is EntityReference target) ||
                !context.InputParameters.Contains(CrmConstants.Parameters.RelatedEntities) ||
                !(context.InputParameters[CrmConstants.Parameters.RelatedEntities] is EntityReferenceCollection relatedRecords))
            {
                RejectProtectedWrite(context, "CRM006");
                return;
            }

            // Protect commercial relationships from either navigation direction.
            foreach (EntityReference relatedRecord in relatedRecords)
            {
                if ((IsProtectedSalesTable(target.LogicalName) &&
                     (IsProtectedSalesTable(relatedRecord.LogicalName) || IsCustomerOrProduct(relatedRecord.LogicalName))) ||
                    (IsCustomerOrProduct(target.LogicalName) && IsProtectedSalesTable(relatedRecord.LogicalName)) ||
                    IsBpfDefinitionLink(target.LogicalName, relatedRecord.LogicalName) ||
                    IsBpfDefinitionLink(relatedRecord.LogicalName, target.LogicalName))
                {
                    tracing?.Trace("PL02 denied {0} between {1} and {2}. CorrelationId: {3}",
                        context.MessageName, target.LogicalName, relatedRecord.LogicalName, context.CorrelationId);
                    RejectProtectedWrite(context, "CRM006");
                }
            }
        }

        private static bool IsBpfDefinitionLink(string bpfTable, string definitionTable)
        {
            return bpfTable == CrmConstants.Tables.OpportunityBpf &&
                   (definitionTable == CrmConstants.Tables.ProcessStage || definitionTable == CrmConstants.Tables.Workflow);
        }

        private static bool IsProtectedSalesTable(string logicalName)
        {
            return logicalName == CrmConstants.Tables.Lead || logicalName == CrmConstants.Tables.Opportunity ||
                   logicalName == CrmConstants.Tables.OpportunityLine || logicalName == CrmConstants.Tables.ApprovalRequest ||
                   logicalName == CrmConstants.Tables.OpportunityBpf;
        }

        private static bool IsCustomerOrProduct(string logicalName)
        {
            return logicalName == CrmConstants.Tables.Account || logicalName == CrmConstants.Tables.Contact || logicalName == CrmConstants.Tables.Product;
        }

        private static int RequireChoice(Entity record, string attribute, IPluginExecutionContext context)
        {
            OptionSetValue value = record.GetAttributeValue<OptionSetValue>(attribute);
            if (value == null)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Required record state is unavailable: " + attribute,
                    context.CorrelationId);
            }
            return value.Value;
        }

        private static void RequireText(Entity record, string attribute, string fieldName, IPluginExecutionContext context)
        {
            if (string.IsNullOrWhiteSpace(record.GetAttributeValue<string>(attribute)))
            {
                throw CrmExeption.Create(
                    "CRM007",
                    fieldName + " is required.",
                    context.CorrelationId);
            }
        }
        private static void ValidateBaseCurrency(PluginContext plugin, Entity record)
        {
            Entity organization = plugin.Service.Retrieve(CrmConstants.Tables.Organization, plugin.Context.OrganizationId,
            new ColumnSet(CrmConstants.Fields.BaseCurrencyId));
            EntityReference baseCurrency = organization.GetAttributeValue<EntityReference>(CrmConstants.Fields.BaseCurrencyId);
            EntityReference currency = record.GetAttributeValue<EntityReference>(CrmConstants.Fields.TransactionCurrencyId);

            if (baseCurrency == null || baseCurrency.Id == Guid.Empty ||
                (currency != null && (currency.LogicalName != CrmConstants.Tables.Currency || currency.Id != baseCurrency.Id)))
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Only the environment base currency is supported.",
                    plugin.Context.CorrelationId);
            }
            if (currency == null)
            {
                if (plugin.Context.MessageName == CrmConstants.Messages.Create)
                    record[CrmConstants.Fields.TransactionCurrencyId] = baseCurrency;
                else
                    RejectProtectedWrite(plugin.Context, "CRM008");
            }
        }
    }
}
