using System;
#if EXT11_DEV_BPF_DIAGNOSTICS
using System.ServiceModel;
#endif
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
                !IsOpportunityPayload(root, parentId, target, message))
            {
                throw CrmExeption.Create("CRM006", "Unauthorized Opportunity command write.", root.CorrelationId);
            }

            if (root.MessageName == CrmConstants.CustomApis.TransitionOpportunity)
            {
                TraceTransitionDispatchContext(plugin.Tracing, "issuing API", root);
                plugin.Tracing.Trace("EXT11 dispatching {0} {1}. Fields={2}; correlation={3}.",
                    message, target.LogicalName, DescribeFields(target), root.CorrelationId);
                IOrganizationService service = internalWrite
                    ? OpportunityProcessService.GetInternalWriterService(plugin, writerId)
                    : CallerAuthorization.GetInitiatingUserService(plugin);
#if EXT11_DEV_BPF_DIAGNOSTICS
                if (target.LogicalName == Tables.OpportunityBpf)
                {
                    DispatchTransitionBpfUpdate(plugin, service, target, writerId);
                    return;
                }
#endif
                service.Update(target);
                return;
            }

            plugin.Tracing.Trace("EXT12 dispatching {0} {1}. InternalWriter={2}; Fields={3}; CorrelationId: {4}",
                message, target.LogicalName, internalWrite, DescribeFields(target), root.CorrelationId);
            IOrganizationService lineService = internalWrite
                ? OpportunityProcessService.GetInternalWriterService(plugin, writerId)
                : CallerAuthorization.GetInitiatingUserService(plugin);
            switch (message)
            {
                case CrmConstants.Messages.Create:
                    if (lineService.Create(target) != target.Id)
                        throw CrmExeption.Create("CRM010", "The created Line identifier is inconsistent.", root.CorrelationId);
                    root.SharedVariables.Add(ChangedLineKey, target.Id);
                    break;
                case CrmConstants.Messages.Delete:
                    TraceLineDeleteIdentity(plugin.Tracing, "issuing API", root, writerId);
                    lineService.Delete(target.LogicalName, target.Id);
                    root.SharedVariables.Add(ChangedLineKey, target.Id);
                    break;
                default:
                    lineService.Update(target);
                    break;
            }
        }

#if EXT11_DEV_BPF_DIAGNOSTICS
        private static void DispatchTransitionBpfUpdate(PluginContext plugin, IOrganizationService service, Entity target, Guid writerId)
        {
            try
            {
                service.Update(target);
            }
            catch (FaultException<OrganizationServiceFault> error)
            {
                try
                {
                    IPluginExecutionContext context = plugin.Context;
                    plugin.Tracing?.Trace("EXT11 BPF Update SDK call failed. IntendedIdentity=configured Internal Writer; " +
                        "IntendedWriterIsInitiator={0}; IntendedWriterIsApiUser={1}; correlation={2}.",
                        writerId == context.InitiatingUserId, writerId == context.UserId, context.CorrelationId);
                    TraceBpfFault(plugin, writerId, error.Detail, "EXT11", CrmConstants.Messages.Update);
                }
                catch (Exception)
                {
                    // A diagnostic failure must not replace the original Dataverse fault.
                }

                throw;
            }
        }
#endif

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
                (HasFields(target, Fields.Total, Fields.MaxDiscount) ||
                 (HasFields(target, Fields.Total, Fields.MaxDiscount, Fields.CurrentApproval) &&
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
                return HasFields(target, Fields.Stage, Fields.Probability);

            bool won = command == "Won";
            if (HasFields(target, Fields.StateCode, Fields.StatusCode))
            {
                return target.GetAttributeValue<OptionSetValue>(Fields.StateCode)?.Value == CrmConstants.RecordState.Inactive &&
                    target.GetAttributeValue<OptionSetValue>(Fields.StatusCode)?.Value ==
                        (won ? CrmConstants.OpportunityStatus.Won : CrmConstants.OpportunityStatus.Lost);
            }

            return won
                ? HasFields(target, Fields.Probability, Fields.ActualCloseDate, Fields.ClosedAmount, Fields.CloseComments)
                : HasFields(target, Fields.Probability, Fields.ActualCloseDate, Fields.ClosedAmount, Fields.CloseComments, Fields.LossReason);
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
