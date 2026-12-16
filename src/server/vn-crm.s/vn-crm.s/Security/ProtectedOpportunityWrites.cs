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
        private const string OpportunityMessageKey = "VN.Internal.OpportunityMessage";
        private const string ChangedLineKey = "VN.Internal.ChangedLine";

        public static void WriteOpportunityChange(PluginContext plugin, Guid parentId, Entity target, Guid writerId,
            string message = CrmConstants.Messages.Update)
        {
            IPluginExecutionContext root = plugin.Context;
            bool internalWrite = IsInternalWrite(target.LogicalName);
            Guid expectedWriter = internalWrite
                ? CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId)
                : root.InitiatingUserId;

            if (!IsLatchedOpportunity(root, parentId) ||
                writerId == Guid.Empty || writerId != expectedWriter ||
                (internalWrite && writerId == root.InitiatingUserId) ||
                root.SharedVariables.Contains(OpportunityWriteKey) ||
                !IsOpportunityPayload(root, parentId, target, message))
            {
                throw CrmExeption.Create("CRM006", "Unauthorized Opportunity command write.", root.CorrelationId);
            }

            root.SharedVariables.Add(OpportunityWriteKey, CopyPayload(target));
            root.SharedVariables.Add(OpportunityWriterKey, writerId);
            root.SharedVariables.Add(OpportunityMessageKey, message);
            try
            {
                IOrganizationService service = internalWrite
                    ? OpportunityProcessService.GetInternalWriterService(plugin, writerId)
                    : plugin.Service;
                switch (message)
                {
                    case CrmConstants.Messages.Create:
                        if (service.Create(target) != target.Id)
                            throw CrmExeption.Create("CRM010", "The created Line identifier is inconsistent.", root.CorrelationId);
                        root.SharedVariables.Add(ChangedLineKey, target.Id);
                        break;
                    case CrmConstants.Messages.Delete:
                        service.Delete(target.LogicalName, target.Id);
                        root.SharedVariables.Add(ChangedLineKey, target.Id);
                        break;
                    default:
                        service.Update(target);
                        break;
                }
            }
            finally
            {
                root.SharedVariables.Remove(OpportunityMessageKey);
                root.SharedVariables.Remove(OpportunityWriterKey);
                root.SharedVariables.Remove(OpportunityWriteKey);
            }
        }

        public static bool IsAuthorizedOpportunityWrite(IPluginExecutionContext context)
        {
            if (!IsValidNestedOperation(context))
                return false;

            IPluginExecutionContext root = context.ParentContext;
            if (!root.SharedVariables.TryGetValue(LatchedOpportunityKey, out object id) || !(id is Guid parentId) ||
                !IsLatchedOpportunity(root, parentId) || root.OrganizationId != context.OrganizationId ||
                !root.SharedVariables.TryGetValue(OpportunityWriterKey, out object writer) ||
                !(writer is Guid writerId) || writerId != context.UserId ||
                !root.SharedVariables.TryGetValue(OpportunityMessageKey, out object writeMessage) ||
                !Equals(context.MessageName, writeMessage) ||
                !root.SharedVariables.TryGetValue(OpportunityWriteKey, out object payload) || !(payload is Entity expected) ||
                !context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input))
                return false;

            Entity target = context.MessageName == CrmConstants.Messages.Delete && input is EntityReference reference
                ? new Entity(reference.LogicalName, reference.Id)
                : input as Entity;
            if (target == null || target.LogicalName != context.PrimaryEntityName || target.LogicalName != expected.LogicalName ||
                target.Id != expected.Id || target.Attributes.Count != expected.Attributes.Count ||
                !IsOpportunityPayload(root, parentId, target, context.MessageName) ||
                IsInternalWrite(target.LogicalName) == (writerId == root.InitiatingUserId))
                return false;

            foreach (var attribute in target.Attributes)
            {
                if (!expected.Attributes.TryGetValue(attribute.Key, out object expectedValue) ||
                    !SameValue(attribute.Value, expectedValue))
                    return false;
            }

            if (target.LogicalName == Tables.OpportunityBpf || target.LogicalName == Tables.ApprovalRequest ||
                context.MessageName == CrmConstants.Messages.Delete)
            {
                Entity previous = EntitySnapshotHelper.RequirePreImage(context);
                string parentField = target.LogicalName == Tables.OpportunityBpf ? Fields.BpfOpportunity : Fields.Opportunity;
                if (previous.Id != target.Id ||
                    !SameReference(previous.GetAttributeValue<EntityReference>(parentField),
                        new EntityReference(Tables.Opportunity, parentId)))
                    return false;

                if (target.LogicalName == Tables.ApprovalRequest &&
                    !Domain.ApprovalRules.ShouldSupersede(previous.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value ?? -1))
                    return false;
            }

            return true;
        }

        private static bool IsInternalWrite(string table)
        {
            return table == Tables.OpportunityBpf || table == Tables.ApprovalRequest;
        }

        private static bool IsOpportunityPayload(IPluginExecutionContext root, Guid parentId, Entity target, string message)
        {
            if (root.MessageName == CrmConstants.CustomApis.TransitionOpportunity)
                return message == CrmConstants.Messages.Update && IsTransitionPayload(root, parentId, target);

            if (root.MessageName != CrmConstants.CustomApis.EditOpportunityLine ||
                !root.InputParameters.TryGetValue(CrmConstants.Parameters.LineId, out object id) || !(id is Guid lineId) ||
                lineId == Guid.Empty || target.Id == Guid.Empty)
                return false;

            string operation = (string)root.InputParameters[CrmConstants.Parameters.Operation];
            bool changed = root.SharedVariables.TryGetValue(ChangedLineKey, out object changedLine) && Equals(changedLine, lineId);
            if (target.LogicalName == Tables.OpportunityLine)
            {
                if (changed || target.Id != lineId)
                    return false;

                if (operation == "Remove")
                    return message == CrmConstants.Messages.Delete && target.Attributes.Count == 0;

                return message == CrmConstants.Messages.Create &&
                    HasFields(target, Fields.Name, Fields.Opportunity, Fields.Product, Fields.OwnerId, Fields.TransactionCurrencyId,
                        Fields.SnapshotName, Fields.SnapshotSku, Fields.UnitPrice, Fields.Quantity, Fields.DiscountPercent,
                        Fields.GrossAmount, Fields.DiscountAmount, Fields.NetAmount) &&
                    SameReference(target.GetAttributeValue<EntityReference>(Fields.Opportunity),
                        new EntityReference(Tables.Opportunity, parentId)) &&
                    root.InputParameters.TryGetValue(CrmConstants.Parameters.ProductId, out object productId) &&
                    productId is Guid product && SameReference(target.GetAttributeValue<EntityReference>(Fields.Product),
                        new EntityReference(Tables.Product, product)) &&
                    Equals(target[Fields.Quantity], root.InputParameters[CrmConstants.Parameters.Quantity]) &&
                    Equals(target[Fields.DiscountPercent], root.InputParameters[CrmConstants.Parameters.DiscountPercent]);
            }

            if (!changed || message != CrmConstants.Messages.Update)
                return false;

            if (target.LogicalName == Tables.ApprovalRequest)
            {
                return HasFields(target, Fields.Result) &&
                    target.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value == CrmConstants.ApprovalResult.Superseded;
            }

            return target.LogicalName == Tables.Opportunity && target.Id == parentId &&
                (HasFields(target, Fields.Total, Fields.MaxDiscount, Fields.LastProgressOn) ||
                 (HasFields(target, Fields.Total, Fields.MaxDiscount, Fields.LastProgressOn, Fields.CurrentApproval) &&
                  target[Fields.CurrentApproval] == null));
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
