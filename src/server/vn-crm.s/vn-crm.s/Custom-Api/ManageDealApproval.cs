using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using vn_crm.s.Security;
using Fields = vn_crm.s.Common.CrmConstants.Fields;
using Tables = vn_crm.s.Common.CrmConstants.Tables;
using Parameters = vn_crm.s.Common.CrmConstants.Parameters;
using System.ServiceModel;

namespace vn_crm.s.CustomApi
{
    public sealed class ManageDealApproval : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            PluginContext plugin = new PluginContext(serviceProvider);
            IPluginExecutionContext context = plugin.Context;
            try
            {
                OpportunityCommand.RequireRoot(context, CrmConstants.CustomApis.ManageDealApproval);
                ApprovalCommandData data = ApprovalCommandData.Read(context);
                if (context.PrimaryEntityName != Tables.Opportunity ||
                    (context.PrimaryEntityId != Guid.Empty && context.PrimaryEntityId != data.Opportunity.Id))
                    throw CrmExeption.Create("CRM013", "The approval Opportunity binding is invalid.", context.CorrelationId);

                if (data.Operation == "RecordDecision")
                {
                    CallerAuthorization.RequireAutomationWorker(plugin);
                    ApprovalRequestPreparation.ValidateDecisionCandidate(plugin, data.Opportunity, data.RequestId.Value, data.ResponderEntraId.Value);
                    throw CrmExeption.Create("CRM013", "Genuine approval response verification is not available.", context.CorrelationId);
                }

                ExecuteBusinessCommand(plugin, data);
            }
           catch (Exception error)
            {
                if (error is FaultException<OrganizationServiceFault> sdkFault)
                {
                    plugin.Tracing.Trace("EXT13 SDK fault: Code={0}; Message={1}", sdkFault.Detail?.ErrorCode, sdkFault.Detail?.Message);
                }

                throw CrmExeption.FromApiFailure(error, context.CorrelationId, plugin.Tracing, "The approval operation could not be completed.");
            }
        }

        internal static Entity ReadParent(PluginContext plugin, ApprovalCommandData data, Guid callerId)
        {
            Entity opportunity = OpportunityCommand.RetrieveAuthorized(plugin, data.Opportunity, callerId,
                Fields.Stage, Fields.Total, Fields.MaxDiscount, Fields.CommandSequence, "modifiedby");
            if (opportunity.Id != data.Opportunity.Id || opportunity.LogicalName != Tables.Opportunity)
                throw CrmExeption.Create("CRM013", "The approval Opportunity binding is invalid.", plugin.Context.CorrelationId);
            return opportunity;
        }

        private static void ExecuteBusinessCommand(PluginContext plugin, ApprovalCommandData data)
        {
            Guid correlationId = plugin.Context.CorrelationId;
            Guid callerId = plugin.Context.InitiatingUserId;
            Entity opportunity = ReadParent(plugin, data, callerId);
            TransactionCoordinator.ValidateRowVersion(opportunity, data.ExpectedRowVersion, correlationId);

            bool submit = data.Operation == "Submit";
            DateTime now = DateTime.UtcNow;
            DateTime submittedOn = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
            Entity request = submit
                ? ApprovalRequestPreparation.PrepareSubmit(plugin, opportunity, callerId, data.GetSubmitRequestId(plugin.Context), submittedOn)
                : ApprovalRequestPreparation.PrepareCancel(plugin, opportunity, callerId, data.RequestId.Value);

            int sequence = TransactionCoordinator.CompareAndBump(plugin, opportunity.Id, data.ExpectedRowVersion);
            plugin.Tracing.Trace("EXT13 resolving Internal Writer.");
            Guid writerId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.InternalWriterId);
            IOrganizationService writer = OpportunityProcessService.GetInternalWriterService(plugin, writerId);
            plugin.Tracing.Trace("EXT13 Internal Writer resolved.");
            int result = submit ? CrmConstants.ApprovalResult.Pending : CrmConstants.ApprovalResult.Cancelled;

            if (submit)
            {
                plugin.Tracing.Trace("EXT13 creating Approval Request.");
                if (writer.Create(request) != request.Id)
                    throw CrmExeption.Create("CRM013", "Approval Request creation could not be verified.", correlationId);
            }
            else
            {
                writer.Update(new Entity(Tables.ApprovalRequest, request.Id) { [Fields.Result] = new OptionSetValue(result) });
            }

            writer.Update(new Entity(Tables.Opportunity, opportunity.Id)
            {
                [Fields.CurrentApproval] = submit ? request.ToEntityReference() : null
            });

            VerifyResult(plugin, writer, opportunity, request, sequence, result, submit);
            WriteResponse(plugin, request.Id, result);
        }

        private static void VerifyResult(PluginContext plugin, IOrganizationService writer, Entity opportunity,
            Entity expected, int sequence, int result, bool submit)
        {
            Entity request = ApprovalRequestPreparation.ReadRequest(writer, expected.Id);
            Entity parent = writer.Retrieve(Tables.Opportunity, opportunity.Id, new ColumnSet(Fields.CurrentApproval, Fields.CommandSequence));
            EntityReference pointer = parent.GetAttributeValue<EntityReference>(Fields.CurrentApproval);
            bool validPointer = submit ? pointer?.LogicalName == Tables.ApprovalRequest && pointer.Id == expected.Id : pointer == null;
            if (parent.Id != opportunity.Id || parent.LogicalName != Tables.Opportunity ||
                parent.GetAttributeValue<int?>(Fields.CommandSequence) != sequence || !validPointer ||
                !ApprovalRequestPreparation.MatchesSnapshot(request, expected, opportunity.GetAttributeValue<EntityReference>(Fields.OwningBusinessUnit), result))
                throw CrmExeption.Create("CRM013", "The saved approval result is inconsistent.", plugin.Context.CorrelationId);
        }

        private static void WriteResponse(PluginContext plugin, Guid requestId, int result)
        {
            plugin.Context.OutputParameters[Parameters.RequestId] = requestId;
            plugin.Context.OutputParameters[Parameters.Result] = result;
            plugin.Context.OutputParameters[Parameters.Accepted] = true;
            plugin.Context.OutputParameters[Parameters.Reason] = string.Empty;
            plugin.Context.OutputParameters[Parameters.CorrelationId] = plugin.Context.CorrelationId.ToString("D");
            plugin.Tracing.Trace("EXT13 completed. Result={0}; CorrelationId={1}", result, plugin.Context.CorrelationId);
        }
    }
}
