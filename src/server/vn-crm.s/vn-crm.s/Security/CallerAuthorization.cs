using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;

namespace vn_crm.s.Security
{
    internal static class CallerAuthorization
    {
        public static IOrganizationService GetInitiatingUserService(PluginContext plugin)
        {
            Guid initiatingUserId = plugin.Context.InitiatingUserId;

            if (initiatingUserId == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The initiating user could not be identified.",
                    plugin.Context.CorrelationId);
            }

            return plugin.ServiceFactory.CreateOrganizationService(initiatingUserId);
        }

        public static Entity RetrieveEnabledCaller(PluginContext plugin)
        {
            IOrganizationService callerService = GetInitiatingUserService(plugin);

            Entity caller = callerService.Retrieve(
                CrmConstants.Tables.SystemUser,
                plugin.Context.InitiatingUserId,
                new ColumnSet("isdisabled", "businessunitid"));

            if (!caller.Contains("isdisabled") || caller.GetAttributeValue<bool>("isdisabled"))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The initiating user is unavailable or disabled.",
                    plugin.Context.CorrelationId);
            }

            if (caller.GetAttributeValue<EntityReference>("businessunitid") == null)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The initiating user's business unit is unavailable.",
                    plugin.Context.CorrelationId);
            }

            return caller;
        }

        public static void RequireRecordAccess(PluginContext plugin, EntityReference record, AccessRights requiredRights)
        {
            IOrganizationService callerService = GetInitiatingUserService(plugin);

            RetrievePrincipalAccessRequest request = new RetrievePrincipalAccessRequest
            {
                Principal = new EntityReference( // The initiating user we want to inspect 
                    CrmConstants.Tables.SystemUser,
                    plugin.Context.InitiatingUserId),
                Target = record
            };

            RetrievePrincipalAccessResponse response =
                (RetrievePrincipalAccessResponse)callerService.Execute(request);

            // Every requested access right must be present.
            if ((response.AccessRights & requiredRights) != requiredRights)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The requested record operation is not authorized.",
                    plugin.Context.CorrelationId);
            }
        }
        public static void RequireTablePrivilege(PluginContext plugin, Guid privilegeId)
        {
            IOrganizationService callerService = GetInitiatingUserService(plugin);

            if (privilegeId == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The required privilege configuration is unavailable.",
                    plugin.Context.CorrelationId);
            }

            RetrieveUserPrivilegesRequest request = new RetrieveUserPrivilegesRequest
            {
                UserId = plugin.Context.InitiatingUserId
            };

            RetrieveUserPrivilegesResponse response =
                (RetrieveUserPrivilegesResponse)callerService.Execute(request);

            bool hasPrivilege = response.RolePrivileges.Any(
                privilege => privilege.PrivilegeId == privilegeId);

            if (!hasPrivilege)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The required table privilege is missing.",
                    plugin.Context.CorrelationId);
            }
        }

        public static bool HasDirectRole(PluginContext plugin, Guid configuredRootRoleId)
        {
            if (configuredRootRoleId == Guid.Empty)
            {
                return false;
            }

            IOrganizationService callerService = GetInitiatingUserService(plugin);

            QueryExpression query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("roleid"),
                TopCount = 1
            };

            // Match the configured role identity, including its BU-specific copies.
            query.Criteria.FilterOperator = LogicalOperator.Or;
            query.Criteria.AddCondition("roleid", ConditionOperator.Equal, configuredRootRoleId);
            query.Criteria.AddCondition("parentrootroleid", ConditionOperator.Equal, configuredRootRoleId);

            LinkEntity userRoleLink = query.AddLink(
                "systemuserroles",
                "roleid",
                "roleid");

            userRoleLink.LinkCriteria.AddCondition(
                "systemuserid",
                ConditionOperator.Equal,
                plugin.Context.InitiatingUserId);

            return callerService.RetrieveMultiple(query).Entities.Count > 0;
        }
        public static void RequireSalesRecordScope(
            PluginContext plugin, Entity record,
            Guid salesRepRoleId, Guid salesManagerRoleId,
            Guid salesAdministratorRoleId) 
        {
            Entity caller = RetrieveEnabledCaller(plugin);

            EntityReference callerBusinessUnit =
                caller.GetAttributeValue<EntityReference>("businessunitid");

            EntityReference recordOwner =
                record.GetAttributeValue<EntityReference>("ownerid");

            EntityReference recordBusinessUnit =
                record.GetAttributeValue<EntityReference>("owningbusinessunit");

            if (recordOwner == null || recordBusinessUnit == null ||
                recordOwner.LogicalName != CrmConstants.Tables.SystemUser)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The record ownership scope is invalid.",
                    plugin.Context.CorrelationId);
            }

            if (HasDirectRole(plugin, salesAdministratorRoleId))
            {
                return;
            }

            if (HasDirectRole(plugin, salesManagerRoleId) &&
                callerBusinessUnit.Id == recordBusinessUnit.Id)
            {
                return;
            }

            if (HasDirectRole(plugin, salesRepRoleId) &&
                recordOwner.Id == plugin.Context.InitiatingUserId &&
                callerBusinessUnit.Id == recordBusinessUnit.Id)
            {
                return;
            }

            throw CrmExeption.Create(
                "CRM006",
                "The record is outside the permitted sales scope.",
                plugin.Context.CorrelationId);
        }
    }
}