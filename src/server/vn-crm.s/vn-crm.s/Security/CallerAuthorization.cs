using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Security
{
    internal static class CallerAuthorization
    {
        public static IOrganizationService GetInitiatingUserService(PluginContext plugin)
        {
            return GetSalesCallerService(plugin, plugin.Context.InitiatingUserId);
        }

        internal static IOrganizationService GetSalesCallerService(PluginContext plugin, Guid salesCallerId)
        {
            if (salesCallerId == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The initiating user could not be identified.",
                    plugin.Context.CorrelationId);
            }

            return plugin.ServiceFactory.CreateOrganizationService(salesCallerId);
        }

        public static void RejectTechnicalSalesCaller(PluginContext plugin, bool includeExecutionUser = false)
        {
            IPluginExecutionContext context = plugin.Context;
            Guid initiatingUser = context.InitiatingUserId;
            Guid executionUser = includeExecutionUser ? context.UserId : initiatingUser;
            RejectTechnicalSalesCaller(plugin, initiatingUser, executionUser);
        }

        internal static void RejectTechnicalSalesCaller(PluginContext plugin, Guid salesCallerId)
        {
            RejectTechnicalSalesCaller(plugin, salesCallerId, salesCallerId);
        }

        private static void RejectTechnicalSalesCaller(PluginContext plugin, Guid salesCallerId, Guid executionUser)
        {
            IPluginExecutionContext context = plugin.Context;
            if (salesCallerId == Guid.Empty || executionUser == Guid.Empty)
                throw CrmExeption.Create("CRM006", "The sales caller could not be identified.", context.CorrelationId);

            foreach (string schemaName in new[] { CrmConfiguration.AutomationWorkerId, CrmConfiguration.InternalWriterId,
                CrmConfiguration.IntegrityReaderId })
            {
                Guid technicalUser = CrmConfiguration.ReadRequiredGuid(plugin, schemaName);
                if (technicalUser == salesCallerId || technicalUser == executionUser)
                    throw CrmExeption.Create("CRM006", "This operation requires an authorized sales user.", context.CorrelationId);
            }
        }

        public static Entity RetrieveEnabledCaller(PluginContext plugin, Guid? salesCallerId = null)
        {
            Guid callerId = salesCallerId ?? plugin.Context.InitiatingUserId;
            IOrganizationService callerService = GetSalesCallerService(plugin, callerId);

            Entity caller = callerService.Retrieve(
                CrmConstants.Tables.SystemUser,
                callerId,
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

        public static void RequireRecordAccess(PluginContext plugin, EntityReference record, AccessRights requiredRights,
            Guid? salesCallerId = null)
        {
            Guid callerId = salesCallerId ?? plugin.Context.InitiatingUserId;
            IOrganizationService callerService = GetSalesCallerService(plugin, callerId);

            RetrievePrincipalAccessRequest request = new RetrievePrincipalAccessRequest
            {
                Principal = new EntityReference(CrmConstants.Tables.SystemUser, callerId),
                Target = record
            };

            RetrievePrincipalAccessResponse response =
                (RetrievePrincipalAccessResponse)callerService.Execute(request);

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
            RequireTablePrivileges(plugin, plugin.Context.InitiatingUserId, tableName, requiredPrivileges);
        }

        internal static void RequireTablePrivileges(PluginContext plugin, Guid salesCallerId, string tableName,
            params PrivilegeType[] requiredPrivileges)
        {
            IOrganizationService callerService = GetSalesCallerService(plugin, salesCallerId);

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
                UserId = salesCallerId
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

        internal static void RequireOrganizationPrivileges(PluginContext plugin, IOrganizationService callerService,
            Guid salesCallerId, string tableName, params PrivilegeType[] requiredPrivileges)
        {
            var metadata = (RetrieveEntityResponse)callerService.Execute(new RetrieveEntityRequest
            {
                LogicalName = tableName,
                EntityFilters = EntityFilters.Entity | EntityFilters.Privileges,
                RetrieveAsIfPublished = false
            });
            if (metadata.EntityMetadata?.OwnershipType != OwnershipTypes.OrganizationOwned)
                throw CrmExeption.Create("CRM006", "The expected organization-owned table is unavailable.", plugin.Context.CorrelationId);

            foreach (PrivilegeType requiredPrivilege in requiredPrivileges)
            {
                SecurityPrivilegeMetadata privilege = metadata.EntityMetadata.Privileges?.FirstOrDefault(
                    item => item.PrivilegeType == requiredPrivilege);
                if (privilege == null || privilege.PrivilegeId == Guid.Empty)
                    throw CrmExeption.Create("CRM006", "The required table privilege is unavailable.", plugin.Context.CorrelationId);

                var effective = (RetrieveUserPrivilegeByPrivilegeIdResponse)callerService.Execute(
                    new RetrieveUserPrivilegeByPrivilegeIdRequest { UserId = salesCallerId, PrivilegeId = privilege.PrivilegeId });
                if (effective.RolePrivileges == null || !effective.RolePrivileges.Any(
                    item => item.PrivilegeId == privilege.PrivilegeId && item.Depth == PrivilegeDepth.Global))
                    throw CrmExeption.Create("CRM006", "The caller does not have organization-level " +
                        requiredPrivilege + " on " + tableName + ".", plugin.Context.CorrelationId);
            }
        }
        public static bool HasDirectRole(PluginContext plugin, Guid configuredRootRoleId)
        {
            return HasDirectRole(plugin,plugin.Context.InitiatingUserId,configuredRootRoleId);
        }

        public static bool HasDirectRole(PluginContext plugin, Guid userId, Guid configuredRootRoleId,
            IOrganizationService callerService = null)
        {
            if (configuredRootRoleId == Guid.Empty || userId == Guid.Empty)
                return false;

            callerService = callerService ?? GetInitiatingUserService(plugin);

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

        public static EntityReference ResolveApprovalManager(PluginContext plugin, Entity opportunity)
        {
            Entity owner = ReadApprovalOwner(plugin, opportunity);
            EntityReference manager = owner.GetAttributeValue<EntityReference>(Fields.ParentSystemUserId);
            RequireEligibleApprovalManager(plugin, opportunity, manager);
            return manager;
        }

        internal static void RequireEligibleApprovalManager(PluginContext plugin, Entity opportunity, EntityReference manager, Guid? responderEntraId = null)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            EntityReference owner = opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId);
            EntityReference unit = opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);
            if (manager?.LogicalName != Tables.SystemUser || manager.Id == Guid.Empty || manager.Id == owner?.Id ||
                unit?.LogicalName != Tables.BusinessUnit || unit.Id == Guid.Empty)
                throw CrmExeption.Create("CRM013", "The deal owner has no eligible Manager.", correlationId);

            Entity record = plugin.Service.Retrieve(Tables.SystemUser, manager.Id,
                new ColumnSet(Fields.IsDisabled, Fields.BusinessUnitId, Fields.ApplicationId, Fields.EntraObjectId));
            Guid entraId = record.GetAttributeValue<Guid>(Fields.EntraObjectId);
            if (manager.Id == CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.AutomationWorkerId) ||
                manager.Id == CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId) ||
                manager.Id == CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.IntegrityReaderId))
                throw CrmExeption.Create("CRM013", "The assigned Manager is not eligible.", correlationId);
            Guid managerRoleId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId);
            if (record.LogicalName != Tables.SystemUser || record.Id != manager.Id ||
                record.GetAttributeValue<bool?>(Fields.IsDisabled) != false || !ReferencesSameUnit(record, unit) ||
                record.GetAttributeValue<Guid>(Fields.ApplicationId) != Guid.Empty || entraId == Guid.Empty ||
                (responderEntraId.HasValue && responderEntraId.Value != entraId) ||
                !HasDirectRole(plugin, manager.Id, managerRoleId, plugin.Service))
                throw CrmExeption.Create("CRM013", "The assigned Manager is not eligible.", correlationId);

            var access = (RetrievePrincipalAccessResponse)plugin.Service.Execute(
                new RetrievePrincipalAccessRequest { Principal = manager, Target = opportunity.ToEntityReference() });
            if ((access.AccessRights & AccessRights.ReadAccess) != AccessRights.ReadAccess)
                throw CrmExeption.Create("CRM013", "The assigned Manager cannot access the Opportunity.", correlationId);
        }

        internal static Entity ReadApprovalOwner(PluginContext plugin, Entity opportunity)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            EntityReference owner = opportunity.GetAttributeValue<EntityReference>(Fields.OwnerId);
            EntityReference unit = opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);
            if (owner?.LogicalName != Tables.SystemUser || owner.Id == Guid.Empty ||
                unit?.LogicalName != Tables.BusinessUnit || unit.Id == Guid.Empty)
                throw CrmExeption.Create("CRM013", "Invalid Opportunity ownership.", correlationId);

            Entity record = plugin.Service.Retrieve(Tables.SystemUser, owner.Id,
                new ColumnSet(Fields.ParentSystemUserId, Fields.BusinessUnitId, Fields.IsDisabled));
            if (record.LogicalName != Tables.SystemUser || record.Id != owner.Id ||
                record.GetAttributeValue<bool?>(Fields.IsDisabled) != false || !ReferencesSameUnit(record, unit))
                throw CrmExeption.Create("CRM013", "The Opportunity owner is not eligible.", correlationId);

            return record;
        }

        private static bool ReferencesSameUnit(Entity user, EntityReference unit)
        {
            EntityReference userUnit = user.GetAttributeValue<EntityReference>(Fields.BusinessUnitId);
            return userUnit?.LogicalName == Tables.BusinessUnit && userUnit.Id == unit.Id;
        }

        public static void RequireSalesRecordScope(
            PluginContext plugin, Entity record,
            Guid salesRepRoleId, Guid salesManagerRoleId,
            Guid salesAdministratorRoleId, Guid? salesCallerId = null)
        {
            Guid callerId = salesCallerId ?? plugin.Context.InitiatingUserId;
            Entity caller = RetrieveEnabledCaller(plugin, callerId);
            IOrganizationService callerService = GetSalesCallerService(plugin, callerId);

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

            if (HasDirectRole(plugin, callerId, salesAdministratorRoleId, callerService))
            {
                return;
            }

            if (HasDirectRole(plugin, callerId, salesManagerRoleId, callerService) &&
                callerBusinessUnit.Id == recordBusinessUnit.Id)
            {
                return;
            }

            if (HasDirectRole(plugin, callerId, salesRepRoleId, callerService) &&
                recordOwner.Id == callerId &&
                callerBusinessUnit.Id == recordBusinessUnit.Id)
            {
                return;
            }

            throw CrmExeption.Create(
                "CRM006",
                "The record is outside the permitted sales scope.",
                plugin.Context.CorrelationId);
        }
        public static void RequireAutomationWorker(PluginContext plugin)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            Guid workerId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.AutomationWorkerId);
            if (plugin.Context.InitiatingUserId != workerId || plugin.Context.UserId != workerId ||
                workerId == CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId) ||
                workerId == CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.IntegrityReaderId))
                throw CrmExeption.Create("CRM013", "An authorized Automation Worker is required.", correlationId);

            Entity worker = plugin.Service.Retrieve(Tables.SystemUser, workerId, new ColumnSet(Fields.IsDisabled, Fields.ApplicationId));
            if (worker.LogicalName != Tables.SystemUser || worker.Id != workerId ||
                worker.GetAttributeValue<bool?>(Fields.IsDisabled) != false || worker.GetAttributeValue<Guid>(Fields.ApplicationId) == Guid.Empty)
                throw CrmExeption.Create("CRM013", "The Automation Worker identity is invalid.", correlationId);
        }
    }
}
