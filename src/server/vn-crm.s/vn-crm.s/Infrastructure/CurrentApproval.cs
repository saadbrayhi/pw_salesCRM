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
    internal static class CurrentApproval
    {
        public static bool IsValidForWon(PluginContext plugin, Entity opportunity, PricingService.OpportunityAmounts amounts,
            EntityReference currency)
        {
            EntityReference pointer = opportunity.GetAttributeValue<EntityReference>(Fields.CurrentApproval);
            if (pointer == null || pointer.LogicalName != Tables.ApprovalRequest || pointer.Id == Guid.Empty)
                return false;

            QueryExpression query = new QueryExpression(Tables.ApprovalRequest)
            {
                ColumnSet = new ColumnSet(Fields.Opportunity, Fields.OwnerId, Fields.OwningBusinessUnit, Fields.DealOwner,
                    Fields.Approver, Fields.Responder, Fields.Total, Fields.MaxDiscount, Fields.Result, Fields.SubmittedOn,
                    Fields.RespondedOn, Fields.TransactionCurrencyId),
                TopCount = 1
            };
            query.Criteria.AddCondition(Fields.ApprovalRequestId, ConditionOperator.Equal, pointer.Id);
            query.Criteria.AddCondition(Fields.Opportunity, ConditionOperator.Equal, opportunity.Id);

            EntityCollection matches = plugin.Service.RetrieveMultiple(query);
            if (matches.Entities.Count != 1)
                return false;

            Entity request = matches.Entities[0];
            EntityReference owner = opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId);
            EntityReference businessUnit = opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);
            EntityReference approver = request.GetAttributeValue<EntityReference>(Fields.Approver);
            EntityReference responder = request.GetAttributeValue<EntityReference>(Fields.Responder);
            DateTime? submitted = request.GetAttributeValue<DateTime?>(Fields.SubmittedOn);
            DateTime? responded = request.GetAttributeValue<DateTime?>(Fields.RespondedOn);
            decimal? total = request.GetAttributeValue<Money>(Fields.Total)?.Value;
            decimal? discount = request.GetAttributeValue<decimal?>(Fields.MaxDiscount);
            EntityReference snapshotOwner = request.GetAttributeValue<EntityReference>(Fields.DealOwner);

            if (!total.HasValue || !discount.HasValue || snapshotOwner?.LogicalName != Tables.SystemUser ||
                !ApprovalRules.IsApprovedSnapshotValid(request.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value ?? -1,
                    opportunity.Id, request.GetAttributeValue<EntityReference>(Fields.Opportunity)?.Id ?? Guid.Empty,
                    pointer.Id, request.Id, owner.Id, snapshotOwner.Id, amounts.Total, total.Value, amounts.MaxDiscount, discount.Value) ||
                !Matches(request, Fields.OwnerId, owner) || !Matches(request, Fields.OwningBusinessUnit, businessUnit) ||
                !OpportunityCommand.MatchesCurrency(request, currency) ||
                approver == null || approver.LogicalName != Tables.SystemUser || approver.Id == Guid.Empty ||
                approver.Id == owner.Id || responder?.LogicalName != Tables.SystemUser || responder.Id != approver.Id ||
                !submitted.HasValue || !responded.HasValue || responded.Value < submitted.Value || responded.Value > DateTime.UtcNow)
                return false;

            QueryExpression managerQuery = new QueryExpression(Tables.SystemUser)
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1
            };
            managerQuery.Criteria.AddCondition(Fields.SystemUserId, ConditionOperator.Equal, approver.Id);
            managerQuery.Criteria.AddCondition(Fields.IsDisabled, ConditionOperator.Equal, false);
            managerQuery.Criteria.AddCondition(Fields.BusinessUnitId, ConditionOperator.Equal, businessUnit.Id);

            if (plugin.Service.RetrieveMultiple(managerQuery).Entities.Count != 1 ||
                !CallerAuthorization.HasDirectRole(plugin, approver.Id,
                    CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId)))
                return false;

            RetrievePrincipalAccessResponse access = (RetrievePrincipalAccessResponse)plugin.Service.Execute(
                new RetrievePrincipalAccessRequest { Principal = approver, Target = opportunity.ToEntityReference() });
            return (access.AccessRights & AccessRights.ReadAccess) == AccessRights.ReadAccess;
        }

        public static bool InvalidateForLineChange(PluginContext plugin, Entity opportunity)
        {
            EntityReference pointer = opportunity.GetAttributeValue<EntityReference>(Fields.CurrentApproval);
            if (pointer == null)
                return false;

            Guid correlationId = plugin.Context.CorrelationId;
            if (pointer.LogicalName != Tables.ApprovalRequest || pointer.Id == Guid.Empty)
                throw CrmExeption.Create("CRM013", "The current approval pointer is inconsistent.", correlationId);

            // Business users retain Request Read only. Check the saved current Request before using the scoped writer.
            Entity request = plugin.Service.Retrieve(pointer.LogicalName, pointer.Id,
                new ColumnSet(Fields.Result, Fields.Opportunity, Fields.OwnerId, Fields.OwningBusinessUnit));
            if (!Matches(request, Fields.Opportunity, opportunity.ToEntityReference()) ||
                !Matches(request, Fields.OwnerId, opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId)) ||
                !Matches(request, Fields.OwningBusinessUnit, opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit)))
                throw CrmExeption.Create("CRM013", "The current approval pointer is inconsistent.", correlationId);

            int result = request.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value ?? -1;
            if (ApprovalRules.ShouldSupersede(result))
            {
                Guid writer = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId);
                Entity update = new Entity(pointer.LogicalName, pointer.Id)
                {
                    [Fields.Result] = new OptionSetValue(CrmConstants.ApprovalResult.Superseded)
                };
                ProtectedOperationScope.WriteOpportunityChange(plugin, opportunity.Id, update, writer);
            }
            else if (result != CrmConstants.ApprovalResult.Rejected && result != CrmConstants.ApprovalResult.Cancelled &&
                result != CrmConstants.ApprovalResult.Superseded)
            {
                throw CrmExeption.Create("CRM013", "The current approval result is inconsistent.", correlationId);
            }

            return true;
        }

        private static bool Matches(Entity record, string field, EntityReference expected)
        {
            EntityReference saved = record.GetAttributeValue<EntityReference>(field);
            return saved != null && saved.LogicalName == expected.LogicalName && saved.Id == expected.Id;
        }
    }
}
