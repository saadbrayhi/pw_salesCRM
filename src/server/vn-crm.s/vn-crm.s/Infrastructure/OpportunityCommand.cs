using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Infrastructure
{
    internal static class OpportunityCommand
    {
        public static void RequireRoot(IPluginExecutionContext context, string message)
        {
            TransactionCoordinator.EnsureTransaction(context);
            if (context.MessageName != message || context.Stage != CrmConstants.Pipeline.MainOperation ||
                context.UserId == Guid.Empty || context.UserId != context.InitiatingUserId)
            {
                throw CrmExeption.Create("CRM006", "Invalid Opportunity command execution context.", context.CorrelationId);
            }
        }

        public static Entity RetrieveOpen(PluginContext plugin, EntityReference target, params string[] fields)
        {
            return RetrieveOpen(plugin, target, plugin.Context.InitiatingUserId, fields);
        }

        internal static Entity RetrieveAuthorized(PluginContext plugin, EntityReference target, Guid salesCallerId, params string[] fields)
        {
            CallerAuthorization.RejectTechnicalSalesCaller(plugin, salesCallerId);

            IOrganizationService caller = salesCallerId == plugin.Context.UserId
                ? plugin.Service
                : CallerAuthorization.GetSalesCallerService(plugin, salesCallerId);

            ColumnSet columns = new ColumnSet(fields);
            columns.AddColumns(Fields.StateCode, Fields.StatusCode, Fields.OwnerId, Fields.OwningBusinessUnit, Fields.TransactionCurrencyId, Fields.CurrentApproval);

            Entity opportunity = caller.Retrieve(target.LogicalName, target.Id, columns);

            CallerAuthorization.RequireSalesRecordScope(plugin, opportunity,
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesRepRoleId),
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId),
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesAdministratorRoleId), salesCallerId);

            CallerAuthorization.RequireTablePrivileges(plugin, salesCallerId, Tables.Opportunity, PrivilegeType.Read, PrivilegeType.Write);
            CallerAuthorization.RequireRecordAccess(plugin, target, AccessRights.ReadAccess | AccessRights.WriteAccess, salesCallerId);

            return opportunity;
        }
        internal static Entity RetrieveOpen(PluginContext plugin, EntityReference target, Guid salesCallerId, params string[] fields)
        {
            Entity opportunity = RetrieveAuthorized(plugin, target, salesCallerId, fields);

            int state = opportunity.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value ?? -1;
            int status = opportunity.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value ?? -1;

            OpportunityRules.ValidateOpenState(state, status, plugin.Context.CorrelationId);

            return opportunity;
        }

        public static EntityReference RequireBaseCurrency(PluginContext plugin, Entity opportunity)
        {
            EntityReference currency = plugin.Service.Retrieve(Tables.Organization, plugin.Context.OrganizationId,
                new ColumnSet(Fields.BaseCurrencyId)).GetAttributeValue<EntityReference>(Fields.BaseCurrencyId);

            if (currency == null || currency.LogicalName != Tables.Currency || currency.Id == Guid.Empty ||
                !MatchesCurrency(opportunity, currency))
            {
                throw CrmExeption.Create("CRM008", "The Opportunity must use the environment base currency.",
                    plugin.Context.CorrelationId);
            }

            return currency;
        }

        public static bool MatchesCurrency(Entity row, EntityReference currency)
        {
            EntityReference saved = row.GetAttributeValue<EntityReference>(Fields.TransactionCurrencyId);
            return saved != null && saved.LogicalName == currency.LogicalName && saved.Id == currency.Id;
        }
    }
}
