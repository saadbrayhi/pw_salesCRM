using System;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using Parameters = vn_crm.s.Common.CrmConstants.Parameters;
using Tables = vn_crm.s.Common.CrmConstants.Tables;

namespace vn_crm.s.CustomApi
{
    internal sealed class ApprovalCommandData
    {
        public EntityReference Opportunity { get; private set; }
        public string Operation { get; private set; }
        public string ExpectedRowVersion { get; private set; }
        public Guid? RequestId { get; private set; }
        public Guid? ResponderEntraId { get; private set; }
        public string Outcome { get; private set; }
        public string Comments { get; private set; }

        private ApprovalCommandData() { }

        public static ApprovalCommandData Read(
            IPluginExecutionContext context)
        {
            return Parse(
                context.InputParameters,
                context.CorrelationId);
        }

        internal static ApprovalCommandData Parse(
            ParameterCollection parameters,
            Guid correlationId)
        {
            if (!parameters.TryGetValue(
                    Parameters.Target, out object target) ||
                !(target is EntityReference opportunity) ||
                opportunity.LogicalName != Tables.Opportunity ||
                opportunity.Id == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "A valid bound Opportunity is required.",
                    correlationId);
            }

            string operation = ReadString(
                parameters, Parameters.Operation, correlationId);

            if (operation != "Submit" &&
                operation != "Cancel" &&
                operation != "RecordDecision")
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "Invalid approval operation.",
                    correlationId);
            }

            var data = new ApprovalCommandData
            {
                Opportunity = opportunity,
                Operation = operation
            };

            if (operation == "Submit" || operation == "Cancel")
            {
                data.ExpectedRowVersion =
                    TransactionCoordinator.NormalizeRowVersion(
                        ReadString(
                            parameters,
                            Parameters.ExpectedRowVersion,
                            correlationId),
                        correlationId);

                RequireAbsent(parameters,
                    Parameters.ResponderEntraId, correlationId);

                RequireAbsent(parameters,
                    Parameters.Outcome, correlationId);

                RequireAbsent(parameters,
                    Parameters.Comments, correlationId);

                if (operation == "Submit")
                {
                    RequireAbsent(parameters,
                        Parameters.RequestId, correlationId);
                }
                else
                {
                    data.RequestId = RequireGuid(
                        parameters,
                        Parameters.RequestId,
                        correlationId);
                }

                return data;
            }

            // RecordDecision requires a fresh server-side RowVersion.
            RequireAbsent(parameters,
                Parameters.ExpectedRowVersion, correlationId);

            data.RequestId = RequireGuid(
                parameters,
                Parameters.RequestId,
                correlationId);

            string responder = ReadString(
                parameters,
                Parameters.ResponderEntraId,
                correlationId);

            if (!Guid.TryParse(responder, out Guid responderId) ||
                responderId == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "A valid responder identity is required.",
                    correlationId);
            }

            data.ResponderEntraId = responderId;

            data.Outcome = ReadString(
                parameters,
                Parameters.Outcome,
                correlationId);

            if (data.Outcome != "Approve" &&
                data.Outcome != "Reject")
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "Outcome must be Approve or Reject.",
                    correlationId);
            }

            data.Comments = ReadString(
                parameters,
                Parameters.Comments,
                correlationId);

            if (data.Comments != null &&
                data.Comments.Length > 2000)
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "Approval comments cannot exceed 2000 characters.",
                    correlationId);
            }

            if (data.Outcome == "Reject" &&
                string.IsNullOrWhiteSpace(data.Comments))
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "Rejection comments are required.",
                    correlationId);
            }

            return data;
        }

        private static string ReadString(
            ParameterCollection parameters,
            string name,
            Guid correlationId)
        {
            if (!parameters.TryGetValue(name, out object value) ||
                value == null)
                return null;

            if (!(value is string text))
            {
                throw CrmExeption.Create(
                    name == Parameters.ExpectedRowVersion
                        ? "CRM021" : "CRM013",
                    "Invalid parameter: " + name,
                    correlationId);
            }

            return text;
        }

        private static Guid RequireGuid(
            ParameterCollection parameters,
            string name,
            Guid correlationId)
        {
            if (!parameters.TryGetValue(name, out object value) ||
                !(value is Guid id) ||
                id == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM013",
                    "A valid " + name + " is required.",
                    correlationId);
            }

            return id;
        }

        private static void RequireAbsent(
            ParameterCollection parameters,
            string name,
            Guid correlationId)
        {
            if (parameters.TryGetValue(name, out object value) &&
                value != null)
            {
                throw CrmExeption.Create(
                    "CRM013",
                    name + " is not allowed for this operation.",
                    correlationId);
            }
        }
    }
}