using System;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;

namespace vn_crm.s.CustomApi
{
    internal sealed class TransitionData
    {
        public EntityReference Opportunity { get; private set; }
        public string Command { get; private set; }
        public string ExpectedRowVersion { get; private set; }
        public int? TargetStage { get; private set; }
        public string Comments { get; private set; }
        public DateTime? ActualCloseDate { get; private set; }
        public int? LossReason { get; private set; }
        private TransitionData() {}
        public static TransitionData Read(IPluginExecutionContext context, ITracingService tracing = null)
        {
        Guid correlationId = context.CorrelationId;
        ParameterCollection parameters = context.InputParameters;

        // Validate bound Opportunity
        if (!parameters.Contains(CrmConstants.Parameters.Target) ||
            !(parameters[CrmConstants.Parameters.Target]
                is EntityReference opportunity) ||
            opportunity.LogicalName != CrmConstants.Tables.Opportunity ||
            opportunity.Id == Guid.Empty)
        {
            throw CrmExeption.Create(
                "CRM006",
                "A valid bound Opportunity is required.",
                correlationId);
        }
        // Validate command
        string command =
            parameters.Contains(CrmConstants.Parameters.Command)
            ? parameters[CrmConstants.Parameters.Command] as string
            : null;

        if (command != "Advance" &&
            command != "Won" &&
            command != "Lost")
        {
            throw CrmExeption.Create(
                "CRM006",
                "Invalid Opportunity transition command.",
                correlationId);
        }

        // Validate RowVersion
        string suppliedVersion =
            parameters.Contains(CrmConstants.Parameters.ExpectedRowVersion)
            ? parameters[CrmConstants.Parameters.ExpectedRowVersion] as string
            : null;

        string expectedVersion =
            TransactionCoordinator.NormalizeRowVersion(
                suppliedVersion, correlationId);

        TransitionData data = new TransitionData
        {
            Opportunity = opportunity,
            Command = command,
            ExpectedRowVersion = expectedVersion
        };

        // Read command-specific parameters
        if (command == "Advance")
        {
            bool present = parameters.TryGetValue(CrmConstants.Parameters.TargetStage, out object suppliedStage);
            tracing?.Trace("EXT11 TargetStage at API entry. Present={0}; SdkType={1}; Value={2}; correlation={3}.",
                present, suppliedStage?.GetType().FullName ?? "(none)",
                suppliedStage is int value ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "(none)",
                correlationId);
            data.TargetStage = ReadOptional<int>(
                parameters,
                CrmConstants.Parameters.TargetStage,
                "CRM006",
                correlationId);
        }
        else
        {
            ReadClosureParameters(data, parameters, correlationId);
        }

        return data;
        }
        internal int ResolveAdvanceStage(int currentStage, Guid correlationId, ITracingService tracing)
        {
            int? expected = OpportunityRules.FindNextStage(currentStage);
            tracing?.Trace("EXT11 Advance stage. Current={0}; Requested={1}; Expected={2}; correlation={3}.",
                currentStage, TargetStage?.ToString() ?? "(omitted)", expected?.ToString() ?? "(none)", correlationId);

            int target = TargetStage ?? expected.GetValueOrDefault();
            OpportunityRules.ValidateTransition(currentStage, target, correlationId);
            return target;
        }

        private static T? ReadOptional<T>(
        ParameterCollection parameters,string parameterName,string errorCode,Guid correlationId) where T : struct
        {
        if (!parameters.Contains(parameterName) ||
            parameters[parameterName] == null)
        {
            return null;
        }

        if (!(parameters[parameterName] is T value))
        {
            throw CrmExeption.Create(
                errorCode,
                "Invalid parameter: " + parameterName,
                correlationId);
        }

        return value;
        }
        private static void ReadClosureParameters(TransitionData data,ParameterCollection parameters,
        Guid correlationId)
        {
            string comments =
                parameters.Contains(CrmConstants.Parameters.Comments)
                ? parameters[CrmConstants.Parameters.Comments] as string
                : null;

            if (string.IsNullOrWhiteSpace(comments))
            {
                throw CrmExeption.Create(
                    "CRM014",
                    "Close comments are required.",
                    correlationId);
            }

            data.Comments = comments.Trim();

            DateTime? actualCloseDate = ReadOptional<DateTime>(
                parameters,
                CrmConstants.Parameters.ActualCloseDate,
                "CRM014",
                correlationId);

            if (!actualCloseDate.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM014",
                    "Actual Close Date is required.",
                    correlationId);
            }

            data.ActualCloseDate = DateTime.SpecifyKind(
                actualCloseDate.Value.Date,
                DateTimeKind.Utc);

            if (data.Command == "Lost")
            {
                data.LossReason = ReadOptional<int>(
                    parameters,
                    CrmConstants.Parameters.LossReasonParam,
                    "CRM014",
                    correlationId);

                if (!data.LossReason.HasValue)
                {
                    throw CrmExeption.Create(
                        "CRM014",
                        "Loss Reason is required.",
                        correlationId);
                }
            }
        }

    }
}