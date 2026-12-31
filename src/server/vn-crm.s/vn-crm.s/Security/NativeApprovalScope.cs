using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.CustomApi;
using vn_crm.s.Infrastructure;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Messages = vn_crm.s.Common.CrmConstants.Messages;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.Security
{
    internal static partial class ProtectedOperationScope
    {
        private static bool IsNativeApprovalWriterAncestor(IPluginExecutionContext child, IPluginExecutionContext root)
        {
            IPluginExecutionContext wrapper = child.ParentContext;
            return IsSynchronousMainOperation(root) && root.MessageName == CrmConstants.CustomApis.ManageDealApproval &&
                wrapper != null && wrapper != root && wrapper.ParentContext == root &&
                IsSynchronousMainOperation(wrapper) && wrapper.MessageName == child.MessageName &&
                wrapper.PrimaryEntityName == child.PrimaryEntityName && wrapper.UserId == child.UserId &&
                SharesTransactionIdentity(child, wrapper) && SharesTransactionIdentity(child, root);
        }

        private static bool IsAuthorizedNativeApprovalWrite(PluginContext plugin, IPluginExecutionContext root)
        {
            IPluginExecutionContext context = plugin.Context;
            ITracingService tracing = plugin.Tracing;
            var data = ApprovalCommandData.Read(root);
            if ((data.Operation != "Submit" && data.Operation != "Cancel") || root.PrimaryEntityName != Tables.Opportunity ||
                (root.PrimaryEntityId != Guid.Empty && root.PrimaryEntityId != data.Opportunity.Id) ||
                !context.InputParameters.TryGetValue(CrmConstants.Parameters.Target, out object input) ||
                !(input is Entity target) || target.Id == Guid.Empty || target.LogicalName != context.PrimaryEntityName ||
                (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != target.Id) || !ValidateLineAuditEchoes(target))
                return DenyProtectedWrite(context, tracing, "EXT13 operation or Target binding is invalid");

            bool submit = data.Operation == "Submit";
            Guid requestId = submit ? data.GetSubmitRequestId(root) : data.RequestId.Value;
            bool request = target.LogicalName == Tables.ApprovalRequest && target.Id == requestId &&
                context.MessageName == (submit ? Messages.Create : Messages.Update);
            bool parent = target.LogicalName == Tables.Opportunity && target.Id == data.Opportunity.Id && context.MessageName == Messages.Update;
            Entity actual = CopyProtectedBusinessPayload(target);
            bool latch = parent && IsSequenceOnlyUpdate(actual);

            if (!request && !parent)
                return DenyProtectedWrite(context, tracing, "EXT13 write is outside the bound approval command");

            Guid callerId = root.UserId;
            Guid writerId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId);
            bool projectedWriter = !latch && context.InitiatingUserId == writerId;
            if (callerId == Guid.Empty || callerId == writerId || context.UserId != (latch ? callerId : writerId) ||
                (projectedWriter ? !IsNativeApprovalWriterAncestor(context, root) : context.InitiatingUserId != callerId))
                return DenyProtectedWrite(context, tracing, "EXT13 executing writer or original sales caller does not match");

            IOrganizationService registrationReader = projectedWriter ? plugin.Service : CallerAuthorization.GetSalesCallerService(plugin, callerId);
            if (!IsRegisteredMainOperation(registrationReader, root, typeof(ManageDealApproval), requireExclusive: true))
                return DenyProtectedWrite(context, tracing, "EXT13 does not originate from the exclusive registered MainOperation");

            // Recover the original business identity only after the registered handler and persisted latch agree.
            if (projectedWriter)
            {
                Entity witness = plugin.Service.Retrieve(Tables.Opportunity, data.Opportunity.Id,
                    new ColumnSet(Fields.CommandSequence, "modifiedby"));
                if (!SameReference(witness.ToEntityReference(), data.Opportunity) ||
                    !HasNativeOpportunityLatch(witness, data.ExpectedRowVersion, callerId))
                    return DenyProtectedWrite(context, tracing, "EXT13 latch cannot corroborate the original sales caller");
            }

            IOrganizationService caller = CallerAuthorization.GetSalesCallerService(plugin, callerId);
            PluginContext business = plugin.WithService(caller);
            Entity opportunity = ManageDealApproval.ReadParent(business, data, callerId);
            EntityReference unit = opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit);
            if (latch)
            {
                ApprovalRequestPreparation.RequireBusinessActor(business, opportunity, callerId, submit);
                return MatchesNativeOpportunityLatch(context, opportunity, actual, data.ExpectedRowVersion)
                    ? AcceptNativeApprovalWrite(context, tracing)
                    : DenyProtectedWrite(context, tracing, "EXT13 latch is not the exact conditional sequence update");
            }

            if (!HasNativeOpportunityLatch(opportunity, data.ExpectedRowVersion, callerId))
                return DenyProtectedWrite(context, tracing, "EXT13 saved parent does not corroborate the successful latch");

            if (!submit)
                ApprovalRequestPreparation.RequireBusinessActor(business, opportunity, callerId, submit: false);

            if (request && !submit)
            {
                ApprovalRequestPreparation.RequireCurrentRequest(business, opportunity, requestId, CrmConstants.ApprovalResult.Pending);
                Entity previous = EntitySnapshotHelper.RequirePreImage(context);
                if (!SameReference(previous.ToEntityReference(), target.ToEntityReference()) ||
                    !SameReference(previous.GetAttributeValue<EntityReference>(Fields.Opportunity), data.Opportunity) ||
                    previous.GetAttributeValue<OptionSetValue>(Fields.Result)?.Value != CrmConstants.ApprovalResult.Pending)
                    return DenyProtectedWrite(context, tracing, "EXT13 Request pre-image does not match the current Pending Request");

                var expected = new Entity(Tables.ApprovalRequest, requestId)
                {
                    [Fields.Result] = new OptionSetValue(CrmConstants.ApprovalResult.Cancelled)
                };
                return MatchesProtectedPayload(context, tracing, actual, expected) && AcceptNativeApprovalWrite(context, tracing);
            }

            if (submit)
            {
                Entity row = request ? target : ApprovalRequestPreparation.ReadRequest(plugin.Service, requestId);
                DateTime now = DateTime.UtcNow;
                if (!(row.GetAttributeValue<DateTime?>(Fields.SubmittedOn) is DateTime submitted) || submitted.Kind == DateTimeKind.Local ||
                    submitted < now.AddMinutes(-5) || submitted > now.AddSeconds(5))
                    return DenyProtectedWrite(context, tracing, "EXT13 Submitted On is not a recent server timestamp");

                Entity expected = ApprovalRequestPreparation.PrepareSubmit(business, opportunity, callerId, requestId, submitted);
                if (request)
                {
                    if (!NormalizeApprovalCreateEchoes(actual, target, unit))
                        return DenyProtectedWrite(context, tracing, "EXT13 Request Create has invalid native defaults or owning BU");
                    return MatchesProtectedPayload(context, tracing, actual, expected) && AcceptNativeApprovalWrite(context, tracing);
                }

                if (!ApprovalRequestPreparation.MatchesSnapshot(row, expected, unit, CrmConstants.ApprovalResult.Pending) ||
                    !SameReference(row.GetAttributeValue<EntityReference>("createdby"), new EntityReference(Tables.SystemUser, writerId)))
                    return DenyProtectedWrite(context, tracing, "EXT13 saved Pending Request does not match the expected Create");
            }
            else
            {
                Entity row = ApprovalRequestPreparation.RequireCurrentRequest(business, opportunity, requestId, CrmConstants.ApprovalResult.Cancelled);
                Entity saved = ApprovalRequestPreparation.ReadRequest(plugin.Service, requestId);
                if (!SameReference(row.ToEntityReference(), saved.ToEntityReference()) ||
                    !SameReference(saved.GetAttributeValue<EntityReference>("modifiedby"), new EntityReference(Tables.SystemUser, writerId)))
                    return DenyProtectedWrite(context, tracing, "EXT13 saved Request does not corroborate Cancel");
            }

            var pointer = new Entity(Tables.Opportunity, opportunity.Id)
            {
                [Fields.CurrentApproval] = submit ? new EntityReference(Tables.ApprovalRequest, requestId) : null
            };
            return MatchesProtectedPayload(context, tracing, actual, pointer) && AcceptNativeApprovalWrite(context, tracing);
        }

        private static bool NormalizeApprovalCreateEchoes(Entity actual, Entity target, EntityReference unit)
        {
            if (actual.Attributes.TryGetValue(Fields.OwningBusinessUnit, out object ownerUnit) &&
                !SameReference(ownerUnit as EntityReference, unit))
                return false;
            if (actual.Attributes.TryGetValue(Fields.StateCode, out object state) &&
                (!(state is OptionSetValue stateValue) || stateValue.Value != CrmConstants.RecordState.Active))
                return false;
            if (actual.Attributes.TryGetValue(Fields.StatusCode, out object status) &&
                (!(status is OptionSetValue statusValue) || statusValue.Value != 1))
                return false;

            actual.Attributes.Remove(Fields.OwningBusinessUnit);
            actual.Attributes.Remove(Fields.StateCode);
            actual.Attributes.Remove(Fields.StatusCode);
            if (!TryNormalizeTimeZoneRuleVersionEcho(actual))
                return false;
            target.Attributes.Remove(Fields.TimeZoneRuleVersionNumber);
            return true;
        }

        private static bool AcceptNativeApprovalWrite(IPluginExecutionContext context, ITracingService tracing)
        {
            tracing?.Trace("PL02 accepted EXT13 {0} {1}. CorrelationId: {2}",
                context.MessageName, context.PrimaryEntityName, context.CorrelationId);
            return true;
        }
    }
}
