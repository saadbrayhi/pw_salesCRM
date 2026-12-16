using System;
using System.ServiceModel;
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
            CallerAuthorization.RejectTechnicalSalesCaller(plugin);

            ColumnSet columns = new ColumnSet(fields);
            columns.AddColumns(Fields.StateCode, Fields.StatusCode, Fields.OwnerId, Fields.OwningBusinessUnit,
                Fields.TransactionCurrencyId, Fields.CurrentApproval);

            Entity opportunity = plugin.Service.Retrieve(target.LogicalName, target.Id, columns);
            CallerAuthorization.RequireSalesRecordScope(plugin, opportunity,
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesRepRoleId),
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId),
                CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesAdministratorRoleId));

            CallerAuthorization.RequireTablePrivileges(plugin, Tables.Opportunity, PrivilegeType.Read, PrivilegeType.Write);
            CallerAuthorization.RequireRecordAccess(plugin, target, AccessRights.ReadAccess | AccessRights.WriteAccess);
            OpportunityRules.ValidateOpenState(
                opportunity.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value ?? -1,
                opportunity.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value ?? -1,
                plugin.Context.CorrelationId);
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

        public static InvalidPluginExecutionException DataverseFailure(PluginContext plugin,
            FaultException<OrganizationServiceFault> exception, string message)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            plugin.Tracing.Trace("{0} Dataverse fault {1}. CorrelationId: {2}",
                plugin.Context.MessageName, exception.Detail?.ErrorCode, correlationId);
            return CrmExeption.Create("CRM006", message, correlationId);
        }
    }
}
