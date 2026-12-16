using System;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Security
{
    internal static partial class ProtectedOperationScope
    {
        private const string LatchedOpportunityKey = "VN.Internal.LatchedOpportunity";
        private const string OpportunityWriteKey = "VN.Internal.OpportunityWrite";
        private const string OpportunityWriterKey = "VN.Internal.OpportunityWriter";

        public static void WriteOpportunityChange(PluginContext plugin, Guid parentId, Entity target, Guid writerId)
        {
            IPluginExecutionContext root = plugin.Context;
            bool internalWrite = target.LogicalName == Tables.OpportunityBpf;
            Guid expectedWriter = internalWrite
                ? CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId)
                : root.InitiatingUserId;

            if (!IsLatchedOpportunity(root, parentId) ||
                writerId == Guid.Empty || writerId != expectedWriter ||
                (internalWrite && writerId == root.InitiatingUserId) ||
                root.SharedVariables.Contains(OpportunityWriteKey) ||
                !IsTransitionPayload(root, parentId, target))
            {
                throw CrmExeption.Create("CRM006", "Unauthorized Opportunity transition write.", root.CorrelationId);
            }

            root.SharedVariables.Add(OpportunityWriteKey, CopyPayload(target));
            root.SharedVariables.Add(OpportunityWriterKey, writerId);
            try
            {
                IOrganizationService service = internalWrite
                    ? plugin.ServiceFactory.CreateOrganizationService(writerId)
                    : plugin.Service;
                service.Update(target);
            }
            finally
            {
                root.SharedVariables.Remove(OpportunityWriterKey);
                root.SharedVariables.Remove(OpportunityWriteKey);
            }
        }

        public static bool IsAuthorizedOpportunityWrite(IPluginExecutionContext context)
        {
            if (!IsValidNestedOperation(context) || context.MessageName != CrmConstants.Messages.Update)
                return false;

            IPluginExecutionContext root = context.ParentContext;
            if (!root.SharedVariables.TryGetValue(LatchedOpportunityKey, out object id) || !(id is Guid parentId) ||
                !IsLatchedOpportunity(root, parentId) || root.OrganizationId != context.OrganizationId ||
                !root.SharedVariables.TryGetValue(OpportunityWriterKey, out object writer) ||
                !(writer is Guid writerId) || writerId != context.UserId ||
                !root.SharedVariables.TryGetValue(OpportunityWriteKey, out object payload) || !(payload is Entity expected) ||
                !context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) || !(input is Entity target) ||
                target.LogicalName != context.PrimaryEntityName || target.LogicalName != expected.LogicalName ||
                target.Id != expected.Id || target.Attributes.Count != expected.Attributes.Count ||
                !IsTransitionPayload(root, parentId, target))
                return false;

            foreach (var attribute in target.Attributes)
            {
                if (!expected.Attributes.TryGetValue(attribute.Key, out object expectedValue) ||
                    !SameValue(attribute.Value, expectedValue))
                    return false;
            }

            if (target.LogicalName == Tables.OpportunityBpf)
            {
                Entity previous = EntitySnapshotHelper.RequirePreImage(context);
                return writerId != root.InitiatingUserId &&
                    SameReference(previous.GetAttributeValue<EntityReference>(Fields.BpfOpportunity),
                        new EntityReference(Tables.Opportunity, parentId));
            }

            return writerId == root.InitiatingUserId;
        }

        private static bool IsLatchedOpportunity(IPluginExecutionContext root, Guid parentId)
        {
            return parentId != Guid.Empty && IsRecognizedOpportunityCommand(root, parentId) &&
                root.SharedVariables.TryGetValue(LatchedOpportunityKey, out object latched) &&
                latched is Guid latchedId && latchedId == parentId;
        }

        private static bool IsTransitionPayload(IPluginExecutionContext root, Guid parentId, Entity target)
        {
            if (root.MessageName != CrmConstants.CustomApis.TransitionOpportunity || target.Id == Guid.Empty)
                return false;

            string command = (string)root.InputParameters[CrmConstants.Parameters.Command];
            if (target.LogicalName == Tables.OpportunityBpf)
                return command == "Advance" && HasFields(target, Fields.ActiveStageId, Fields.TraversedPath);

            if (target.LogicalName != Tables.Opportunity || target.Id != parentId)
                return false;

            if (command == "Advance")
                return HasFields(target, Fields.Stage, Fields.Probability, Fields.StageEnteredOn, Fields.LastProgressOn);

            bool won = command == "Won";
            if (HasFields(target, Fields.StateCode, Fields.StatusCode))
            {
                return target.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value == CrmConstants.RecordState.Inactive &&
                    target.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value ==
                        (won ? CrmConstants.OpportunityStatus.Won : CrmConstants.OpportunityStatus.Lost);
            }

            return won
                ? HasFields(target, Fields.Probability, Fields.ActualCloseDate, Fields.ClosedAmount, Fields.CloseComments, Fields.LastProgressOn)
                : HasFields(target, Fields.Probability, Fields.ActualCloseDate, Fields.ClosedAmount, Fields.CloseComments, Fields.LastProgressOn, Fields.LossReason);
        }

        private static bool HasFields(Entity target, params string[] fields)
        {
            if (target.Attributes.Count != fields.Length)
                return false;

            foreach (string field in fields)
            {
                if (!target.Contains(field))
                    return false;
            }

            return true;
        }
    }
}
