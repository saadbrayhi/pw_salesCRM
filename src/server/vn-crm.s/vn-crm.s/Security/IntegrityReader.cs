using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;

namespace vn_crm.s.Security
{
    internal static class IntegrityReader
    {
        private static IOrganizationService GetIntegrityReadService(PluginContext plugin)
        {
            Guid readerId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.IntegrityReaderId);
            if (readerId == plugin.Context.InitiatingUserId ||
                readerId == CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.AutomationWorkerId) ||
                readerId == CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid integrity reader identity.",
                    plugin.Context.CorrelationId);
            }
            return plugin.ServiceFactory.CreateOrganizationService(readerId);
        }
        public static bool HasOpenOpportunityForCustomer(PluginContext plugin, EntityReference customer)
        {
            string customerLookup;
            
            switch (customer.LogicalName)
            {
                case CrmConstants.Tables.Account:
                    customerLookup = "vn_account";
                    break;
                case CrmConstants.Tables.Contact:
                    customerLookup = "vn_primarycontact";
                    break;
                default:
                    throw CrmExeption.Create(
                        "CRM006",
                        "Unsupported customer reference.",
                        plugin.Context.CorrelationId);
            }
            QueryExpression query = new QueryExpression(CrmConstants.Tables.Opportunity)
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1
            };
            query.Criteria.AddCondition(customerLookup, ConditionOperator.Equal, customer.Id);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, CrmConstants.RecordState.Active);

            return GetIntegrityReadService(plugin).RetrieveMultiple(query).Entities.Count > 0;
        }
        public static bool HasProductReferences(PluginContext plugin, Guid productId)
        {
            QueryExpression query = new QueryExpression(CrmConstants.Tables.OpportunityLine)
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1
            };
            query.Criteria.AddCondition("vn_product", ConditionOperator.Equal, productId);

            return GetIntegrityReadService(plugin).RetrieveMultiple(query).Entities.Count > 0;
        }
    }
}