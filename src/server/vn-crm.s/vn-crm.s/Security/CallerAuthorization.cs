using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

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

        public static void RejectTechnicalSalesCaller(PluginContext plugin, bool includeExecutionUser = false)
        {
            IPluginExecutionContext context = plugin.Context;
            Guid initiatingUser = context.InitiatingUserId;
            Guid executionUser = includeExecutionUser ? context.UserId : initiatingUser;

            if (initiatingUser == Guid.Empty || executionUser == Guid.Empty)
                throw CrmExeption.Create("CRM006", "The sales caller could not be identified.", context.CorrelationId);

            foreach (string schemaName in new[] { CrmConfiguration.AutomationWorkerId, CrmConfiguration.InternalWriterId,
                CrmConfiguration.IntegrityReaderId })
            {
                Guid technicalUser = CrmConfiguration.ReadRequiredGuid(plugin, schemaName);
                if (technicalUser == initiatingUser || technicalUser == executionUser)
                    throw CrmExeption.Create("CRM006", "This operation requires an authorized sales user.", context.CorrelationId);
            }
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
        public static void RequireTablePrivileges(PluginContext plugin, string tableName, params PrivilegeType[] requiredPrivileges)
        {
            IOrganizationService callerService = GetInitiatingUserService(plugin);

            RetrieveEntityRequest metadataRequest = new RetrieveEntityRequest
            {
                LogicalName = tableName,
                EntityFilters = EntityFilters.Privileges,
                RetrieveAsIfPublished = false
            };

            RetrieveEntityResponse metadataResponse =
                (RetrieveEntityResponse)callerService.Execute(metadataRequest);

            SecurityPrivilegeMetadata[] tablePrivileges =
                metadataResponse.EntityMetadata.Privileges;

            RetrieveUserPrivilegesRequest userRequest = new RetrieveUserPrivilegesRequest
            {
                UserId = plugin.Context.InitiatingUserId
            };

            RetrieveUserPrivilegesResponse userResponse =
                (RetrieveUserPrivilegesResponse)callerService.Execute(userRequest);

            foreach (PrivilegeType requiredPrivilege in requiredPrivileges)
            {
                SecurityPrivilegeMetadata privilege = tablePrivileges?.FirstOrDefault(
                    item => item.PrivilegeType == requiredPrivilege);

                if (privilege == null || !userResponse.RolePrivileges.Any(
                    item => item.PrivilegeId == privilege.PrivilegeId))
                {
                    throw CrmExeption.Create(
                        "CRM006",
                        "The caller does not have the required " +
                        requiredPrivilege + " privilege on " + tableName + ".",
                        plugin.Context.CorrelationId);
                }
            }
        }

        public static bool HasDirectRole(PluginContext plugin, Guid configuredRootRoleId)
        {
            return HasDirectRole(
                plugin,
                plugin.Context.InitiatingUserId,
                configuredRootRoleId);
        }

        public static bool HasDirectRole(PluginContext plugin, Guid userId, Guid configuredRootRoleId)
        {
            if (configuredRootRoleId == Guid.Empty || userId == Guid.Empty)
                return false;

            IOrganizationService callerService = GetInitiatingUserService(plugin);

            QueryExpression query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("roleid"),
                TopCount = 1
            };

            query.Criteria.FilterOperator = LogicalOperator.Or;

            query.Criteria.AddCondition(
                "roleid", ConditionOperator.Equal, configuredRootRoleId);

            query.Criteria.AddCondition(
                "parentrootroleid", ConditionOperator.Equal, configuredRootRoleId);

            LinkEntity userRoleLink = query.AddLink(
                "systemuserroles",
                "roleid",
                "roleid");

            userRoleLink.LinkCriteria.AddCondition(
                "systemuserid",
                ConditionOperator.Equal,
                userId);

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