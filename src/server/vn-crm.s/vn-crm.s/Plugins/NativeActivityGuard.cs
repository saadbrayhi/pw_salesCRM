using System;
using System.Linq;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Messages = vn_crm.s.Common.CrmConstants.Messages;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Plugins
{
    public sealed class NativeActivityGuard : IPlugin
    {
        private const string Regarding = "regardingobjectid";
        private const string ScheduledStart = "scheduledstart";
        private const string ScheduledEnd = "scheduledend";
        private const string ActualStart = "actualstart";
        private const string ActualEnd = "actualend";
        private const string Direction = "directioncode";
        private const string AutomationKey = "vn_automationkey";
        private const string PartyId = "partyid";
        private const string Participation = "participationtypemask";

        public void Execute(IServiceProvider serviceProvider)
        {
            PluginContext plugin = new PluginContext(serviceProvider);
            IPluginExecutionContext context = plugin.Context;
            if (context.Stage != CrmConstants.Pipeline.PreOperation || context.Mode != CrmConstants.Pipeline.Synchronous)
                throw Error(context, "CRM016", "Invalid native activity guard registration.");

            try
            {
                ValidateOperation(plugin, CallerAuthorization.GetInitiatingUserService(plugin));
            }
            catch (FaultException<OrganizationServiceFault> error)
            {
                plugin.Tracing.Trace("PL03 Dataverse fault {0}. CorrelationId: {1}",
                    error.Detail?.ErrorCode, context.CorrelationId);
                throw Error(context, "CRM016", "The activity or a related record could not be validated.");
            }
        }

        private static void ValidateOperation(PluginContext plugin, IOrganizationService caller)
        {
            IPluginExecutionContext context = plugin.Context;
            if (context.MessageName == Messages.Associate || context.MessageName == Messages.Disassociate)
            {
                ValidateRelationship(context, caller);
                return;
            }

            if (context.PrimaryEntityName == Tables.ActivityPointer)
            {
                EntityReference activity = GetTargetReference(context);
                if (activity == null || IsProtectedActivity(caller, activity))
                    throw Error(context, "CRM015", "Use the individual Task or Phone Call to update this activity.");
                return;
            }

            if (!IsConcreteActivity(context.PrimaryEntityName))
                return;

            switch (context.MessageName)
            {
                case Messages.Create:
                case Messages.Update:
                    if (!context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) ||
                        !(input is Entity target) || target.LogicalName != context.PrimaryEntityName)
                        throw Error(context, "CRM016", "The activity target is unavailable.");

                    ValidateSave(plugin, caller, target, context.MessageName == Messages.Create);
                    return;

                case "SetState":
                case "SetStateDynamicEntity":
                    EntityReference reference = GetTargetReference(context);
                    if (reference == null || reference.LogicalName != context.PrimaryEntityName ||
                        !context.InputParameters.TryGetValue("State", out object state) || !(state is OptionSetValue newState) ||
                        !context.InputParameters.TryGetValue("Status", out object status) || !(status is OptionSetValue newStatus))
                        throw Error(context, "CRM015", "The activity state change is invalid.");

                    Entity stateChange = new Entity(reference.LogicalName, reference.Id)
                    {
                        [Fields.StateCode] = newState,
                        [Fields.StatusCode] = newStatus
                    };
                    ValidateSave(plugin, caller, stateChange, false);
                    return;

                case Messages.Delete:
                case "Assign":
                    throw Error(context, "CRM015", "This activity cannot be deleted or reassigned.");

                default:
                    throw Error(context, "CRM015", "Use a supported native Task or Phone Call operation.");
            }
        }

        private static void ValidateSave(PluginContext plugin, IOrganizationService caller, Entity target, bool isCreate)
        {
            IPluginExecutionContext context = plugin.Context;
            CallerAuthorization.RejectTechnicalSalesCaller(plugin);
            bool phone = target.LogicalName == Tables.PhoneCall;
            Entity saved = null;
            Entity scopeRecord;

            if (isCreate)
            {
                CallerAuthorization.RequireTablePrivileges(plugin, Tables.ActivityPointer, PrivilegeType.Create, PrivilegeType.Append);
                Entity callerUser = CallerAuthorization.RetrieveEnabledCaller(plugin);
                EntityReference owner = target.GetAttributeValue<EntityReference>(Fields.OwnerId)
                    ?? new EntityReference(Tables.SystemUser, context.InitiatingUserId);
                if (owner.Id != context.InitiatingUserId || owner.LogicalName != Tables.SystemUser)
                    throw Error(context, "CRM015", "Create the activity under your own ownership.");

                scopeRecord = new Entity(target.LogicalName)
                {
                    [Fields.OwnerId] = owner,
                    [Fields.OwningBusinessUnit] = callerUser.GetAttributeValue<EntityReference>(Fields.BusinessUnitId)
                };
            }
            else
            {
                if (target.Id == Guid.Empty)
                    throw Error(context, "CRM016", "The activity identifier is unavailable.");

                CallerAuthorization.RequireRecordAccess(plugin, target.ToEntityReference(),
                    AccessRights.ReadAccess | AccessRights.WriteAccess);
                ColumnSet columns = new ColumnSet(Fields.OwnerId, Fields.OwningBusinessUnit, Fields.StateCode, Fields.StatusCode,
                    Regarding, ScheduledStart, ScheduledEnd, ActualStart, ActualEnd);
                if (phone)
                    columns.AddColumns(Direction, "from", "to");

                saved = caller.Retrieve(target.LogicalName, target.Id, columns);
                scopeRecord = saved;
                if (saved.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value != 0)
                    throw Error(context, "CRM015", "Completed or cancelled activity history is read-only.");

                if (target.Contains(Fields.OwnerId) || target.Contains(Fields.OwningBusinessUnit))
                    throw Error(context, "CRM015", "Activity ownership cannot be changed here.");
            }

            Guid rep = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesRepRoleId);
            Guid manager = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId);
            Guid admin = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesAdministratorRoleId);
            CallerAuthorization.RequireSalesRecordScope(plugin, scopeRecord, rep, manager, admin);

            if (!phone && target.Contains(AutomationKey) && (!isCreate || target[AutomationKey] != null))
                throw Error(context, "CRM015", "The generated Task key is protected.");

            Entity effective = isCreate ? target : EntitySnapshotHelper.MergeAttributes(saved, target);
            EntityReference regarding = effective.GetAttributeValue<EntityReference>(Regarding);
            if (regarding == null || regarding.Id == Guid.Empty || !IsSupportedRegarding(regarding.LogicalName))
                throw Error(context, "CRM016", "Choose a supported Lead, Opportunity, Account or Contact for Regarding.");

            if (regarding.LogicalName == Tables.Lead || regarding.LogicalName == Tables.Opportunity)
            {
                Entity parent = caller.Retrieve(regarding.LogicalName, regarding.Id,
                    new ColumnSet(Fields.OwnerId, Fields.OwningBusinessUnit));
                CallerAuthorization.RequireSalesRecordScope(plugin, parent, rep, manager, admin);
            }

            CallerAuthorization.RequireRecordAccess(plugin, regarding, AccessRights.ReadAccess | AccessRights.AppendToAccess);
            if (!isCreate && target.Contains(Regarding) && EntitySnapshotHelper.HasLookupChanged(saved, effective, Regarding))
                CallerAuthorization.RequireRecordAccess(plugin, target.ToEntityReference(), AccessRights.AppendAccess);

            ValidateDates(context, effective);
            ValidateStatus(context, caller, target);
            if (phone)
            {
                if ((target.Contains(Direction) || !isCreate) && !effective.GetAttributeValue<bool?>(Direction).HasValue)
                    throw Error(context, "CRM016", "Phone Call direction is required.");

                ValidateParties(plugin, effective, "from", 1, isCreate || target.Contains("from"));
                ValidateParties(plugin, effective, "to", 2, isCreate || target.Contains("to"));
            }
        }
        
        private static void ValidateDates(IPluginExecutionContext context, Entity activity)
        {
            DateTime? scheduledEnd = activity.GetAttributeValue<DateTime?>(ScheduledEnd);
            DateTime? scheduledStart = activity.GetAttributeValue<DateTime?>(ScheduledStart);
            DateTime? actualStart = activity.GetAttributeValue<DateTime?>(ActualStart);
            DateTime? actualEnd = activity.GetAttributeValue<DateTime?>(ActualEnd);

            if (!scheduledEnd.HasValue || scheduledStart > scheduledEnd)
                throw Error(context, "CRM016", "Scheduled End is required and must be on or after Scheduled Start.");

            if (actualStart > actualEnd)
                throw Error(context, "CRM015", "Actual End must be on or after Actual Start.");
        }

        private static void ValidateStatus(IPluginExecutionContext context, IOrganizationService caller, Entity target)
        {
            if (!target.Contains(Fields.StateCode) && !target.Contains(Fields.StatusCode))
                return;

            int? state = target.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value;
            int? status = target.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value;
            if ((target.Contains(Fields.StateCode) && !state.HasValue) ||
                (target.Contains(Fields.StatusCode) && !status.HasValue))
                throw Error(context, "CRM015", "The activity state or status reason is invalid.");

            if (!state.HasValue && status == -1)
                return;

            RetrieveAttributeResponse response = (RetrieveAttributeResponse)caller.Execute(new RetrieveAttributeRequest
            {
                EntityLogicalName = target.LogicalName,
                LogicalName = Fields.StatusCode,
                RetrieveAsIfPublished = false
            });
            StatusAttributeMetadata metadata = response.AttributeMetadata as StatusAttributeMetadata;
            StatusOptionMetadata[] options = metadata?.OptionSet?.Options.OfType<StatusOptionMetadata>().ToArray();
            if (options == null || options.Length == 0)
                throw Error(context, "CRM015", "The native activity status metadata is unavailable.");

            // The native default is used for a state-only operation or legacy status -1.
            bool valid = status.HasValue && status.Value != -1
                ? options.Any(option => option.Value == status && (!state.HasValue || option.State == state))
                : state.HasValue && options.Any(option => option.State == state);
            if (!valid)
                throw Error(context, "CRM015", "The status reason is invalid for this activity table or state.");
        }

        private static void ValidateParties(PluginContext plugin, Entity activity, string attribute, int role, bool verifyAccess)
        {
            IPluginExecutionContext context = plugin.Context;
            EntityCollection parties = activity.GetAttributeValue<EntityCollection>(attribute);
            if (parties == null || parties.Entities.Count == 0)
                throw Error(context, "CRM016", "Phone Calls require both From and To participants.");

            foreach (Entity party in parties.Entities)
            {
                EntityReference reference = party.GetAttributeValue<EntityReference>(PartyId);
                int? participation = party.GetAttributeValue<OptionSetValue>(Participation)?.Value;
                if (party.LogicalName != Tables.ActivityParty || reference == null || reference.Id == Guid.Empty ||
                    (reference.LogicalName != Tables.Account && reference.LogicalName != Tables.Contact &&
                     reference.LogicalName != Tables.SystemUser) || (participation.HasValue && participation.Value != role))
                    throw Error(context, "CRM016", "Phone Call participants must be supported resolved Users, Accounts or Contacts.");

                if (verifyAccess)
                    CallerAuthorization.RequireRecordAccess(plugin, reference, AccessRights.ReadAccess);
            }
        }

        private static void ValidateRelationship(IPluginExecutionContext context, IOrganizationService caller)
        {
            if (!context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) ||
                !(input is EntityReference target) ||
                !context.InputParameters.TryGetValue(CrmConstants.Parameters.RelatedEntities, out object related) ||
                !(related is EntityReferenceCollection records))
                return;

            foreach (EntityReference row in records)
            {
                if ((IsActivityRelationshipPeer(row.LogicalName) && IsProtectedActivity(caller, target)) ||
                    (IsActivityRelationshipPeer(target.LogicalName) && IsProtectedActivity(caller, row)))
                    throw Error(context, "CRM016", "Use the native activity save to change Regarding or participants.");
            }
        }

        private static bool IsProtectedActivity(IOrganizationService caller, EntityReference row)
        {
            if (row.LogicalName != Tables.ActivityPointer)
                return IsConcreteActivity(row.LogicalName);

            if (row.Id == Guid.Empty)
                return true;

            Entity activity = caller.Retrieve(Tables.ActivityPointer, row.Id, new ColumnSet("activitytypecode"));
            string table = activity.GetAttributeValue<string>("activitytypecode");
            return string.IsNullOrEmpty(table) || IsConcreteActivity(table);
        }

        private static bool IsConcreteActivity(string table)
        {
            return table == Tables.Task || table == Tables.PhoneCall;
        }

        private static bool IsSupportedRegarding(string table)
        {
            return table == Tables.Lead || table == Tables.Opportunity || table == Tables.Account || table == Tables.Contact;
        }

        private static bool IsActivityRelationshipPeer(string table)
        {
            return IsSupportedRegarding(table) || table == Tables.SystemUser || table == Tables.ActivityParty;
        }

        private static EntityReference GetTargetReference(IPluginExecutionContext context)
        {
            if (!context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input))
                context.InputParameters.TryGetValue("EntityMoniker", out input);

            return input is Entity entity ? entity.ToEntityReference() : input as EntityReference;
        }

        private static InvalidPluginExecutionException Error(IPluginExecutionContext context, string code, string message)
        {
            return CrmExeption.Create(code, message, context.CorrelationId);
        }
    }
}
