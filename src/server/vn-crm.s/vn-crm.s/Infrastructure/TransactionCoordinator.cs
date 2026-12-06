using System;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;

namespace vn_crm.s.Infrastructure
{
    internal static class TransactionCoordinator
    {
        private const string CommandSequence ="vn_commandsequence";
        private const int ConcurrencyVersionMismatch =-2147088254;
        public static void EnsureTransaction(
            IPluginExecutionContext context)
        {
            if (context.Mode != 0 ||
                !context.IsInTransaction)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "A synchronous transaction is required.",
                    context.CorrelationId);
            }
        }
        // Accept SDK RowVersion or Web API ETag.
        public static string NormalizeRowVersion(
            string rowVersion,
            Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(rowVersion))
            {
                throw CrmExeption.Create(
                    "CRM021",
                    "RowVersion is required. Refresh the record.",
                    correlationId);
            }

            string value = rowVersion.Trim();

            if (value.StartsWith(
                    "W/\"", StringComparison.Ordinal) &&
                value.EndsWith(
                    "\"", StringComparison.Ordinal))
            {
                value = value.Substring(
                    3, value.Length - 4);
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                throw CrmExeption.Create(
                    "CRM021",
                    "Invalid RowVersion. Refresh the record.",
                    correlationId);
            }
            return value;
        }
        public static void ValidateRowVersion(
            Entity record,
            string expectedRowVersion,
            Guid correlationId)
        {
            string expected = NormalizeRowVersion(
                expectedRowVersion, correlationId);

            if (!string.Equals(
                record.RowVersion,
                expected,
                StringComparison.Ordinal))
            {
                throw CrmExeption.Create(
                    "CRM021",
                    "The record has changed. Refresh before retrying.",
                    correlationId);
            }
        }
        public static int CompareAndBump(
            PluginContext plugin,
            Guid opportunityId,
            string expectedRowVersion)
        {
            EnsureTransaction(plugin.Context);

            Guid correlationId = plugin.Context.CorrelationId;

            string expected = NormalizeRowVersion(expectedRowVersion, correlationId);
            Entity opportunity = plugin.Service.Retrieve(
                CrmConstants.Tables.Opportunity,
                opportunityId,
                new ColumnSet(CommandSequence));

            ValidateRowVersion(
                opportunity,
                expected,
                correlationId);

            if (!opportunity.Contains(CommandSequence) ||
                !(opportunity[CommandSequence] is int))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Opportunity command sequence is unavailable.",
                    correlationId);
            }

            int currentSequence =
                opportunity.GetAttributeValue<int>(
                    CommandSequence);

            if (currentSequence < 0 ||
                currentSequence == int.MaxValue)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid opportunity command sequence.",
                    correlationId);
            }

            int nextSequence = currentSequence + 1;

            Entity update = new Entity(
                CrmConstants.Tables.Opportunity,
                opportunityId);

            update.RowVersion = expected;
            update[CommandSequence] = nextSequence;

            UpdateRequest request = new UpdateRequest
            {
                Target = update,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            };

            try
            {
                plugin.Service.Execute(request);
            }
            catch (FaultException<OrganizationServiceFault> ex)
            {
                if (ex.Detail.ErrorCode ==
                    ConcurrencyVersionMismatch)
                {
                    throw CrmExeption.Create(
                        "CRM021",
                        "The record has changed. Refresh before retrying.",
                        correlationId);
                }

                throw;
            }

            plugin.Tracing.Trace(
                "EXT02 parent latch acquired. " +
                "CommandSequence: {0}. CorrelationId: {1}",
                nextSequence,
                correlationId);

            return nextSequence;
        }
    }
}