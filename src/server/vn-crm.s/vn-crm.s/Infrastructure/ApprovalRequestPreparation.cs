using System;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Infrastructure
{
    internal static class ApprovalRequestPreparation
    {
        internal static Entity PrepareSubmit(PluginContext plugin,Entity opportunity,
        Guid callerId,Guid requestId,DateTime submittedOn)
        {
            Guid correlationId = plugin.Context.CorrelationId;

            CallerAuthorization.RequireSalesRecordScope(
                plugin,
                opportunity,
                CrmConfiguration.ReadRequiredGuid(
                    plugin, CrmConfiguration.SalesRepRoleId),
                CrmConfiguration.ReadRequiredGuid(
                    plugin, CrmConfiguration.SalesManagerRoleId),
                Guid.Empty,
                callerId);

            OpportunityRules.ValidateOpenState(
                opportunity.GetAttributeValue<OptionSetValue>(
                    Fields.StateCode)?.Value ?? -1,
                opportunity.GetAttributeValue<OptionSetValue>(
                    Fields.StatusCode)?.Value ?? -1,
                correlationId);

            int stage = opportunity
                .GetAttributeValue<OptionSetValue>(
                    Fields.Stage)?.Value ?? -1;

            if (stage != CrmConstants.OpportunityStage.Propose &&
                stage != CrmConstants.OpportunityStage.Close)
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "Approval requires Propose or Close stage.",
                    correlationId);
            }

            if (opportunity.GetAttributeValue<EntityReference>(
                Fields.CurrentApproval) != null)
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "A current approval request already exists.",
                    correlationId);
            }

            EntityReference currency =
                OpportunityCommand.RequireBaseCurrency(
                    plugin, opportunity);

            PricingService.OpportunityAmounts amounts =
                OpportunityLineTotals.Read(
                    plugin, opportunity, currency);

            if (opportunity.GetAttributeValue<Money>(
                    Fields.Total)?.Value != amounts.Total ||
                opportunity.GetAttributeValue<decimal?>(
                    Fields.MaxDiscount) != amounts.MaxDiscount)
            {
                throw CrmExeption.Create(
                    "CRM009",
                    "Opportunity totals are inconsistent.",
                    correlationId);
            }

            bool requiresApproval =
                ApprovalRules.RequiresApproval(
                    amounts.Total,
                    amounts.MaxDiscount,
                    CrmConfiguration.ReadRequiredDecimal(
                        plugin, CrmConfiguration.ApprovalAmount),
                    CrmConfiguration.ReadRequiredDecimal(
                        plugin, CrmConfiguration.ApprovalDiscount));

            if (!requiresApproval)
            {
                throw CrmExeption.Create(
                    "CRM022",
                    "Approval is not required.",
                    correlationId);
            }

            EntityReference manager =
                CallerAuthorization.ResolveApprovalManager(
                    plugin, opportunity);

            EntityReference owner =
                opportunity.GetAttributeValue<EntityReference>(
                    Fields.OwnerId);

            return new Entity(Tables.ApprovalRequest, requestId)
            {
                [Fields.Name] = "Approval " + requestId.ToString("D"),
                [Fields.Opportunity] = opportunity.ToEntityReference(),
                [Fields.OwnerId] = owner,
                [Fields.DealOwner] = owner,
                [Fields.Approver] = manager,
                [Fields.Total] = new Money(amounts.Total),
                [Fields.MaxDiscount] = amounts.MaxDiscount,
                [Fields.TransactionCurrencyId] = currency,
                [Fields.SubmittedOn] = submittedOn,
                [Fields.Result] = new OptionSetValue(
                    CrmConstants.ApprovalResult.Pending)
            };
        }

        internal static Entity PrepareCancel(
            PluginContext plugin,
            Entity opportunity,
            Guid callerId,
            Guid requestId)
        {
            Guid correlationId = plugin.Context.CorrelationId;

            Guid adminRoleId =
                CrmConfiguration.ReadRequiredGuid(
                    plugin,
                    CrmConfiguration.SalesAdministratorRoleId);

            if (!CallerAuthorization.HasDirectRole(
                plugin, callerId, adminRoleId, plugin.Service))
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "Only a Sales Administrator can cancel approval.",
                    correlationId);
            }

            Entity request = CurrentApproval.ReadForLineChange(
                plugin.Service,
                opportunity,
                correlationId);

            if (request == null ||
                request.Id != requestId ||
                request.GetAttributeValue<OptionSetValue>(
                    Fields.Result)?.Value !=
                    CrmConstants.ApprovalResult.Pending)
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "Only the current Pending request can be cancelled.",
                    correlationId);
            }

            return new Entity(Tables.ApprovalRequest, request.Id)
            {
                [Fields.Result] = new OptionSetValue(
                    CrmConstants.ApprovalResult.Cancelled)
            };
        }
    }
}