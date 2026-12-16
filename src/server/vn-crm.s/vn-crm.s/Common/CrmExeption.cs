using System;
using System.ServiceModel;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;


namespace vn_crm.s.Common
{
    internal static class CrmExeption
    {
        private const int ConcurrencyVersionMismatch = -2147088254;
        private static readonly Regex BusinessError = new Regex(
            @"\A(CRM(?:00[1-9]|010|01[2-8]|02[0-2])): ([^\r\n]+)\r?\nCorrelation ID: ([0-9a-fA-F-]{36})(?:\r?\n|\z)",
            RegexOptions.CultureInvariant);

        public static InvalidPluginExecutionException FromApiFailure(Exception error, Guid correlationId,
            ITracingService tracing, string fallbackMessage)
        {
            if (error is InvalidPluginExecutionException)
            {
                InvalidPluginExecutionException businessError = ReadBusinessError(error.Message);
                if (businessError != null)
                    return businessError;
            }

            OrganizationServiceFault fault = (error as FaultException<OrganizationServiceFault>)?.Detail;
            bool staleVersion = false;
            for (OrganizationServiceFault detail = fault; detail != null; detail = detail.InnerFault)
            {
                staleVersion |= detail.ErrorCode == ConcurrencyVersionMismatch;
                InvalidPluginExecutionException businessError = ReadBusinessError(detail.Message);
                if (businessError != null)
                    return businessError;
            }

            if (staleVersion)
                return Create("CRM021", "The record has changed. Refresh before retrying.", correlationId);

            tracing?.Trace("Unhandled CRM command failure. Type: {0}. SDK code: {1}. Correlation ID: {2}",
                error.GetType().Name, fault?.ErrorCode, correlationId);
            return Create("CRM006", fallbackMessage, correlationId);
        }

        private static InvalidPluginExecutionException ReadBusinessError(string text)
        {
            Match message = BusinessError.Match(text ?? string.Empty);
            return message.Success && Guid.TryParseExact(message.Groups[3].Value, "D", out Guid correlationId)
                ? Create(message.Groups[1].Value, message.Groups[2].Value, correlationId)
                : null;
        }

        public static InvalidPluginExecutionException Create(
           string code,
           string message,
           Guid correlationId)
        {
            return new InvalidPluginExecutionException(
                $"{code}: {message}\n" +
                $"Correlation ID: {correlationId}"
            );
        }
    }
}
