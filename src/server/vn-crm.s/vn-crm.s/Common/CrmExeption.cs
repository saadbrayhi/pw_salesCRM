using System;
using Microsoft.Xrm.Sdk;


namespace vn_crm.s.Common
{
    internal class CrmExeption
    {
        public static InvalidPluginExecutionException Create(
           string code,
           string message,
           Guid correlationId)//An identifier obtained from the Dataverse execution context, helping us correlate an error with technical diagnostic information.
        {
            return new InvalidPluginExecutionException(
                $"{code}: {message}\n" +
                $"Correlation ID: {correlationId}"
            );
        }
    }
}
