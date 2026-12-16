using System;
using System.Collections.Generic;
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
            if (ProtectedOperationScope.IsAuthorizedQualificationWrite(context) ||
                ProtectedOperationScope.IsAuthorizedOpportunityWrite(context))
                return;

            if (context.MessageName == CrmConstants.Messages.Associate ||
                context.MessageName == CrmConstants.Messages.Disassociate)
            {
                ValidateRelationshipOperation(context);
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
                if (ProtectedOperationScope.IsAuthorizedOpportunitySequenceUpdate(context))
                    return;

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

            foreach (string attribute in target.Attributes.Keys)
            {
                if (LeadConversionFields.Contains(attribute) ||
                    (!OrdinaryLeadFields.Contains(attribute) && attribute != CrmConstants.Fields.OwnerId &&
                     attribute != CrmConstants.Fields.TransactionCurrencyId && attribute != CrmConstants.Fields.LeadId))
                    RejectProtectedWrite(plugin.Context, "CRM005");
            }

            int state = target.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode)?.Value ?? CrmConstants.RecordState.Active;
            int status = target.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StatusCode)?.Value
                ?? CrmConstants.LeadStatus.New;

            if (state != CrmConstants.RecordState.Active || status != CrmConstants.LeadStatus.New)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "A new Lead must start as Active/New.",
                    correlationId);
            }
            EntityReference owner = target.GetAttributeValue<EntityReference>(CrmConstants.Fields.OwnerId);

            if (owner != null &&
                (owner.LogicalName != CrmConstants.Tables.SystemUser || owner.Id != plugin.Context.InitiatingUserId))
            {
                RejectProtectedWrite(plugin.Context, "CRM018");
            }

            if (target.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Source) == null)
                target[CrmConstants.Fields.Source] = new OptionSetValue(CrmConstants.LeadSource.Referral);

            if (target.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Rating) == null)
                target[CrmConstants.Fields.Rating] = new OptionSetValue(CrmConstants.LeadRating.Warm);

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

            LeadRules.ValidateOpenState(previousState, previousStatus, correlationId);

            foreach (string attribute in target.Attributes.Keys)
            {
                if (attribute == CrmConstants.Fields.OwnerId || attribute == CrmConstants.Fields.OwningBusinessUnit)
                    RejectProtectedWrite(context, "CRM018");

                if (!OrdinaryLeadFields.Contains(attribute))
                    RejectProtectedWrite(context, "CRM005");
            }

            ValidateBaseCurrency(plugin, effectiveRecord);
            int nextState = RequireChoice(effectiveRecord, CrmConstants.Fields.StateCode, context);
            int nextStatus = RequireChoice(effectiveRecord, CrmConstants.Fields.StatusCode, context);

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
                ValidateLeadDisqualification(plugin, target, effectiveRecord, previousState, previousStatus);
                return;
            }

            RejectProtectedWrite(context, "CRM005");
        }

        private static void ValidateLeadDisqualification(PluginContext plugin, Entity target, Entity effectiveRecord,
            int previousState, int previousStatus)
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

                plugin.ServiceFactory
                    .CreateOrganizationService(plugin.Context.InitiatingUserId)
                    .Retrieve(
                        CrmConstants.Tables.Lead,
                        duplicateOf.Id,
                        new ColumnSet(false));
            }

            target[CrmConstants.Fields.DisqualificationComments] =
                effectiveRecord.GetAttributeValue<string>(CrmConstants.Fields.DisqualificationComments).Trim();

            target[CrmConstants.Fields.DisqualifiedOn] = DateTime.UtcNow;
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
            foreach (string attribute in target.Attributes.Keys)
            {
                if (attribute == CrmConstants.Fields.OwnerId || attribute == CrmConstants.Fields.OwningBusinessUnit)
                    RejectProtectedWrite(context, "CRM018");

                if (!OrdinaryOpportunityFields.Contains(attribute))
                    RejectProtectedWrite(context, "CRM006");
            }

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

        private static void ValidateRelationshipOperation(IPluginExecutionContext context)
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
                    (IsCustomerOrProduct(target.LogicalName) && IsProtectedSalesTable(relatedRecord.LogicalName)))
                {
                    RejectProtectedWrite(context, "CRM006");
                }
            }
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
