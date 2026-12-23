using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Parameters = vn_crm.s.Common.CrmConstants.Parameters;

namespace vn_crm.s.CustomApi
{
    public sealed class TransitionOpportunity : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            PluginContext plugin = new PluginContext(serviceProvider);
            IPluginExecutionContext context = plugin.Context;
            try
            {
                OpportunityCommand.RequireRoot(context, CrmConstants.CustomApis.TransitionOpportunity);
                ExecuteTransition(plugin, TransitionData.Read(context, plugin.Tracing));
            }
            catch (Exception error)
            {
                throw CrmExeption.FromApiFailure(error, context.CorrelationId, plugin.Tracing,
                    "The Opportunity transition could not be completed.");
            }
        }

        internal static readonly string[] ValidationFields =
        {
            Fields.Stage, Fields.Account, Fields.PrimaryContact, Fields.Need, Fields.DecisionMaker, Fields.NextStep,
            Fields.ProposalSummary, Fields.ExpectedCloseDate, Fields.Total, Fields.MaxDiscount, Fields.CreatedOn,
            Fields.CommandSequence, "modifiedby", Fields.Probability, Fields.StageEnteredOn, Fields.LastProgressOn
        };

        private static void ExecuteTransition(PluginContext plugin, TransitionData data)
        {
            IPluginExecutionContext context = plugin.Context;
            Entity opportunity = OpportunityCommand.RetrieveOpen(plugin, data.Opportunity, ValidationFields);
            TransactionCoordinator.ValidateRowVersion(opportunity, data.ExpectedRowVersion, context.CorrelationId);

            int currentStage = ReadStage(opportunity, context.CorrelationId);
            plugin.Tracing.Trace("EXT11 {0} dispatching conditional Opportunity sequence update. CorrelationId: {1}",
                data.Command, context.CorrelationId);
            int sequence = TransactionCoordinator.CompareAndBump(plugin, opportunity.Id, data.ExpectedRowVersion);
            DateTime now = DateTime.UtcNow;
            DateTime earliestProgress = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));

            int stage = currentStage;
            int status = CrmConstants.OpportunityStatus.Open;
            Entity commercial;
            if (data.Command == "Advance")
            {
                commercial = BuildAdvanceUpdate(plugin, data, opportunity);
                stage = commercial.GetAttributeValue<OptionSetValue>(Fields.Stage).Value;
                ProtectedOperationScope.WriteOpportunityChange(plugin, opportunity.Id, commercial, context.InitiatingUserId);
                OpportunityProcessService.AdvanceInstance(plugin, opportunity.Id, currentStage, stage);
            }
            else
            {
                commercial = BuildCloseUpdate(plugin, data, opportunity);
                Entity outcome = BuildOutcome(data);
                status = outcome.GetAttributeValue<OptionSetValue>(Fields.StatusCode).Value;
                ProtectedOperationScope.WriteOpportunityChange(plugin, opportunity.Id, commercial, context.InitiatingUserId);
                ProtectedOperationScope.WriteOpportunityChange(plugin, opportunity.Id, outcome, context.InitiatingUserId);
            }

            ProtectedOperationScope.VerifyTransitionResult(plugin, data, commercial, stage, status, sequence, earliestProgress);
            context.OutputParameters[Parameters.Stage] = stage;
            context.OutputParameters[Parameters.StatusReason] = status;
            context.OutputParameters[Parameters.CommandSequence] = sequence;
            context.OutputParameters[Parameters.CorrelationId] = context.CorrelationId.ToString("D");
        }

        private static bool HasActiveMatchingCustomer(IOrganizationService service, Entity opportunity)
        {
            EntityReference accountRef =
                opportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.Account);

            EntityReference contactRef =
                opportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.PrimaryContact);

            if (accountRef == null || contactRef == null ||
                accountRef.LogicalName != CrmConstants.Tables.Account ||
                contactRef.LogicalName != CrmConstants.Tables.Contact)
                return false;

            Entity account = service.Retrieve(
                accountRef.LogicalName, accountRef.Id,
                new ColumnSet(CrmConstants.Fields.StateCode));

            Entity contact = service.Retrieve(
                contactRef.LogicalName, contactRef.Id,
                new ColumnSet(
                    CrmConstants.Fields.StateCode,
                    CrmConstants.Fields.NativeParentCustomer));

            EntityReference parentAccount =
                contact.GetAttributeValue<EntityReference>(CrmConstants.Fields.NativeParentCustomer);

            return account.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode)?.Value
                        == CrmConstants.RecordState.Active &&
                contact.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode)?.Value
                        == CrmConstants.RecordState.Active &&
                parentAccount != null &&
                parentAccount.LogicalName == CrmConstants.Tables.Account &&
                parentAccount.Id == accountRef.Id;
        }
        internal static int ReadStage(Entity opportunity, Guid correlationId)
        {
            int stage = opportunity.GetAttributeValue<OptionSetValue>(Fields.Stage)?.Value ?? -1;
            OpportunityRules.GetProbability(stage, correlationId);
            return stage;
        }

        internal static Entity BuildAdvanceUpdate(PluginContext plugin, TransitionData data, Entity opportunity)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            int currentStage = ReadStage(opportunity, correlationId);
            int targetStage = data.ResolveAdvanceStage(currentStage, correlationId, plugin.Tracing);

            bool hasActiveCustomer = HasActiveMatchingCustomer(plugin.Service, opportunity);
            bool requiresLines = targetStage == CrmConstants.OpportunityStage.Propose || targetStage == CrmConstants.OpportunityStage.Close;
            decimal total = 0m;
            if (requiresLines)
                total = ReadConsistentAmounts(plugin, opportunity, OpportunityCommand.RequireBaseCurrency(plugin, opportunity)).Total;

            OpportunityRules.ValidateStageReadiness(targetStage,
                opportunity.GetAttributeValue<string>(Fields.Need),
                opportunity.GetAttributeValue<string>(Fields.DecisionMaker),
                opportunity.GetAttributeValue<string>(Fields.NextStep),
                hasActiveCustomer, total > 0m, total,
                opportunity.GetAttributeValue<string>(Fields.ProposalSummary),
                opportunity.GetAttributeValue<DateTime?>(Fields.ExpectedCloseDate), correlationId);

            return new Entity(opportunity.LogicalName, opportunity.Id)
            {
                [Fields.Stage] = new OptionSetValue(targetStage),
                [Fields.Probability] = OpportunityRules.GetProbability(targetStage, correlationId)
            };
        }

        internal static Entity BuildCloseUpdate(PluginContext plugin, TransitionData data, Entity opportunity)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            int currentStage = ReadStage(opportunity, correlationId);
            DateTime utcNow = DateTime.UtcNow;
            DateTime? createdOn = opportunity.GetAttributeValue<DateTime?>(Fields.CreatedOn);
            if (!createdOn.HasValue)
                throw CrmExeption.Create("CRM014", "Opportunity Created On is unavailable.", correlationId);

            int state = opportunity.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value ?? -1;
            int openStatus = opportunity.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value ?? -1;
            bool won = data.Command == "Won";
            decimal closedAmount = 0m;

            if (won)
            {
                EntityReference currency = OpportunityCommand.RequireBaseCurrency(plugin, opportunity);
                PricingService.OpportunityAmounts amounts = ReadConsistentAmounts(plugin, opportunity, currency);
                bool approvalRequired = ApprovalRules.RequiresApproval(amounts.Total, amounts.MaxDiscount,
                    CrmConfiguration.ReadRequiredDecimal(plugin, CrmConfiguration.ApprovalAmount),
                    CrmConfiguration.ReadRequiredDecimal(plugin, CrmConfiguration.ApprovalDiscount));
                bool approved = approvalRequired && CurrentApproval.IsValidForWon(plugin, opportunity, amounts, currency);
                OpportunityRules.ValidateWon(state, openStatus, currentStage, amounts.Total > 0m, amounts.Total,
                    data.Comments, data.ActualCloseDate, createdOn.Value, utcNow, approvalRequired, approved, correlationId);
                closedAmount = amounts.Total;
            }
            else
            {
                OpportunityRules.ValidateLost(state, openStatus, data.LossReason, data.Comments, data.ActualCloseDate,
                    createdOn.Value, utcNow, correlationId);
            }

            Entity close = new Entity(opportunity.LogicalName, opportunity.Id)
            {
                [Fields.Probability] = won ? 100 : 0,
                [Fields.ClosedAmount] = new Money(closedAmount),
                [Fields.ActualCloseDate] = data.ActualCloseDate.Value,
                [Fields.CloseComments] = data.Comments
            };
            if (!won)
                close[Fields.LossReason] = new OptionSetValue(data.LossReason.Value);

            return close;
        }

        internal static Entity BuildOutcome(TransitionData data)
        {
            return new Entity(data.Opportunity.LogicalName, data.Opportunity.Id)
            {
                [Fields.StateCode] = new OptionSetValue(CrmConstants.RecordState.Inactive),
                [Fields.StatusCode] = new OptionSetValue(data.Command == "Won"
                    ? CrmConstants.OpportunityStatus.Won : CrmConstants.OpportunityStatus.Lost)
            };
        }

        private static PricingService.OpportunityAmounts ReadConsistentAmounts(PluginContext plugin, Entity opportunity,
            EntityReference currency)
        {
            PricingService.OpportunityAmounts amounts = OpportunityLineTotals.Read(plugin, opportunity, currency);
            if (opportunity.GetAttributeValue<Money>(Fields.Total)?.Value != amounts.Total ||
                opportunity.GetAttributeValue<decimal?>(Fields.MaxDiscount) != amounts.MaxDiscount)
            {
                throw CrmExeption.Create("CRM009", "Opportunity totals do not match the saved Lines.", plugin.Context.CorrelationId);
            }

            return amounts;
        }
    }
}