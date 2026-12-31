using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Infrastructure
{
    internal static class ApprovalRequestPreparation
    {
        private static readonly string[] SnapshotFields =
        {
            Fields.Name, Fields.DealOwner, Fields.Approver, Fields.Total, Fields.MaxDiscount, Fields.TransactionCurrencyId,
            Fields.SubmittedOn, Fields.Responder, Fields.RespondedOn, Fields.ResponseComments
        };

        internal static Entity PrepareSubmit(PluginContext plugin, Entity opportunity, Guid callerId, Guid requestId, DateTime submittedOn)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            RequireBusinessActor(plugin, opportunity, callerId, submit: true);
            RequireOpen(opportunity, correlationId);

            int stage = opportunity.GetAttributeValue<OptionSetValue>(Fields.Stage)?.Value ?? -1;
            if (stage != CrmConstants.OpportunityStage.Propose && stage != CrmConstants.OpportunityStage.Close)
                throw CrmExeption.Create("CRM013", "Approval requires Propose or Close stage.", correlationId);

            if (opportunity.GetAttributeValue<EntityReference>(Fields.CurrentApproval) != null)
                throw CrmExeption.Create("CRM013", "A current approval request already exists.", correlationId);

            EntityReference currency = OpportunityCommand.RequireBaseCurrency(plugin, opportunity);
            PricingService.OpportunityAmounts amounts = ReadValidatedAmounts(plugin, opportunity, currency);
            if (!ApprovalRules.RequiresApproval(amounts.Total, amounts.MaxDiscount,
                CrmConfiguration.ReadRequiredDecimal(plugin, CrmConfiguration.ApprovalAmount),
                CrmConfiguration.ReadRequiredDecimal(plugin, CrmConfiguration.ApprovalDiscount)))
                throw CrmExeption.Create("CRM022", "Approval is not required.", correlationId);

            EntityReference manager = CallerAuthorization.ResolveApprovalManager(plugin, opportunity);
            EntityReference owner = opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId);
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
                [Fields.Result] = new OptionSetValue(CrmConstants.ApprovalResult.Pending)
            };
        }

        internal static Entity PrepareCancel(PluginContext plugin, Entity opportunity, Guid callerId, Guid requestId)
        {
            RequireBusinessActor(plugin, opportunity, callerId, submit: false);
            return RequireCurrentRequest(plugin, opportunity, requestId, CrmConstants.ApprovalResult.Pending);
        }

        internal static void RequireBusinessActor(PluginContext plugin, Entity opportunity, Guid callerId, bool submit)
        {
            if (submit)
            {
                CallerAuthorization.RequireSalesRecordScope(plugin, opportunity,
                    CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesRepRoleId),
                    CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId), Guid.Empty, callerId);
                CallerAuthorization.RequireRecordAccess(plugin, opportunity.ToEntityReference(), AccessRights.AppendToAccess, callerId);
                return;
            }

            Guid adminRoleId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesAdministratorRoleId);
            if (!CallerAuthorization.HasDirectRole(plugin, callerId, adminRoleId, plugin.Service))
                throw CrmExeption.Create("CRM013", "Only a Sales Administrator can cancel approval.", plugin.Context.CorrelationId);
        }

        internal static void ValidateDecisionCandidate(PluginContext plugin, EntityReference target, Guid requestId, Guid responderEntraId)
        {
            // These are preconditions. No input property proves a human responded to an approval.
            Guid correlationId = plugin.Context.CorrelationId;
            Entity opportunity = plugin.Service.Retrieve(target.LogicalName, target.Id,
                new ColumnSet(Fields.StateCode, Fields.StatusCode, Fields.OwnerId, Fields.OwningBusinessUnit,
                    Fields.CurrentApproval, Fields.Total, Fields.MaxDiscount, Fields.TransactionCurrencyId));
            if (opportunity.LogicalName != target.LogicalName || opportunity.Id != target.Id)
                throw CrmExeption.Create("CRM013", "The approval Opportunity is unavailable.", correlationId);

            RequireOpen(opportunity, correlationId);
            Entity request = RequireCurrentRequest(plugin, opportunity, requestId, CrmConstants.ApprovalResult.Pending);
            CallerAuthorization.ReadApprovalOwner(plugin, opportunity);

            EntityReference currency = OpportunityCommand.RequireBaseCurrency(plugin, opportunity);
            PricingService.OpportunityAmounts amounts = ReadValidatedAmounts(plugin, opportunity, currency);
            if (!OpportunityCommand.MatchesCurrency(request, currency) ||
                request.GetAttributeValue<Money>(Fields.Total)?.Value != amounts.Total ||
                request.GetAttributeValue<decimal?>(Fields.MaxDiscount) != amounts.MaxDiscount)
                throw CrmExeption.Create("CRM013", "The current approval snapshots do not match the Opportunity.", correlationId);

            CallerAuthorization.RequireEligibleApprovalManager(plugin, opportunity,
                request.GetAttributeValue<EntityReference>(Fields.Approver), responderEntraId);
        }

        internal static Entity RequireCurrentRequest(PluginContext plugin, Entity opportunity, Guid requestId, int result)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            Entity request = CurrentApproval.ReadForLineChange(plugin.Service, opportunity, correlationId, SnapshotFields);
            if (request == null || request.Id != requestId || !HasResult(request, result) || !HasNoResponse(request))
                throw CrmExeption.Create("CRM013", "The current approval Request does not match the requested operation.", correlationId);
            if (!MatchesReference(request.GetAttributeValue<EntityReference>(Fields.DealOwner),
                    opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId)) ||
                !(request.GetAttributeValue<DateTime?>(Fields.SubmittedOn) is DateTime submitted) || submitted == default(DateTime))
                throw CrmExeption.Create("CRM013", "The current approval snapshot is incomplete.", correlationId);
            return request;
        }

        internal static Entity ReadRequest(IOrganizationService service, Guid requestId)
        {
            var columns = new ColumnSet(Fields.Result, Fields.Opportunity, Fields.OwnerId, Fields.OwningBusinessUnit, "createdby", "modifiedby");
            columns.AddColumns(SnapshotFields);
            return service.Retrieve(Tables.ApprovalRequest, requestId, columns);
        }

        internal static bool MatchesSnapshot(Entity actual, Entity expected, EntityReference unit, int result)
        {
            return actual.LogicalName == Tables.ApprovalRequest && actual.Id == expected.Id && HasResult(actual, result) &&
                HasNoResponse(actual) &&
                MatchesReference(actual.GetAttributeValue<EntityReference>(Fields.Opportunity), expected.GetAttributeValue<EntityReference>(Fields.Opportunity)) &&
                MatchesReference(actual.GetAttributeValue<EntityReference>(Fields.OwnerId), expected.GetAttributeValue<EntityReference>(Fields.OwnerId)) &&
                MatchesReference(actual.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit), unit) &&
                MatchesReference(actual.GetAttributeValue<EntityReference>(Fields.DealOwner), expected.GetAttributeValue<EntityReference>(Fields.DealOwner)) &&
                MatchesReference(actual.GetAttributeValue<EntityReference>(Fields.Approver), expected.GetAttributeValue<EntityReference>(Fields.Approver)) &&
                MatchesReference(actual.GetAttributeValue<EntityReference>(Fields.TransactionCurrencyId), expected.GetAttributeValue<EntityReference>(Fields.TransactionCurrencyId)) &&
                actual.GetAttributeValue<string>(Fields.Name) == expected.GetAttributeValue<string>(Fields.Name) &&
                actual.GetAttributeValue<Money>(Fields.Total)?.Value == expected.GetAttributeValue<Money>(Fields.Total)?.Value &&
                actual.GetAttributeValue<decimal?>(Fields.MaxDiscount) == expected.GetAttributeValue<decimal?>(Fields.MaxDiscount) &&
                actual.GetAttributeValue<DateTime?>(Fields.SubmittedOn) == expected.GetAttributeValue<DateTime?>(Fields.SubmittedOn);
        }

        private static bool HasResult(Entity request, int result)
        {
            return request.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value == result;
        }

        private static bool HasNoResponse(Entity request)
        {
            return request.GetAttributeValue<EntityReference>(Fields.Responder) == null &&
                !request.GetAttributeValue<DateTime?>(Fields.RespondedOn).HasValue &&
                request.GetAttributeValue<string>(Fields.ResponseComments) == null;
        }

        private static bool MatchesReference(EntityReference actual, EntityReference expected)
        {
            return actual != null && expected != null && actual.Id != Guid.Empty &&
                actual.Id == expected.Id && actual.LogicalName == expected.LogicalName;
        }

        private static void RequireOpen(Entity opportunity, Guid correlationId)
        {
            OpportunityRules.ValidateOpenState(opportunity.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value ?? -1,
                opportunity.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value ?? -1, correlationId);
        }

        private static PricingService.OpportunityAmounts ReadValidatedAmounts(PluginContext plugin, Entity opportunity, EntityReference currency)
        {
            PricingService.OpportunityAmounts amounts = OpportunityLineTotals.Read(plugin, opportunity, currency);
            if (opportunity.GetAttributeValue<Money>(Fields.Total)?.Value != amounts.Total ||
                opportunity.GetAttributeValue<decimal?>(Fields.MaxDiscount) != amounts.MaxDiscount)
                throw CrmExeption.Create("CRM009", "Opportunity totals are inconsistent.", plugin.Context.CorrelationId);

            return amounts;
        }
    }
}
