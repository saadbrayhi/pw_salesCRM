using System;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;

namespace vn_crm.s.Infrastructure
{
    internal static class CrmConfiguration
    {
        public const string ApprovalAmount = "vn_ApprovalAmount";
        public const string ApprovalDiscount = "vn_ApprovalDiscount";
        public const string MaxDiscount = "vn_MaxDiscount";
        public const string StaleDays = "vn_StaleDays";
        public const string EscalationDays = "vn_EscalationDays";
        public const string SalesRepRoleId = "vn_SalesRepRoleId";
        public const string SalesManagerRoleId = "vn_SalesManagerRoleId";
        public const string SalesAdministratorRoleId = "vn_SalesAdministratorRoleId";
        public const string SalesABusinessUnitId = "vn_SalesABusinessUnitId";
        public const string SalesBBusinessUnitId = "vn_SalesBBusinessUnitId";
        public const string InternalWriterId = "vn_InternalWriterId";
        public const string IntegrityReaderId = "vn_IntegrityReaderId";
        public const string AutomationWorkerId = "vn_AutomationWorkerId";
        private static string ReadRequiredValue(PluginContext plugin, string schemaName)
        {
            OrganizationRequest request = new OrganizationRequest("RetrieveEnvironmentVariableValue");
            request["DefinitionSchemaName"] = schemaName;
            OrganizationResponse response = plugin.Service.Execute(request);

            if (!response.Results.Contains("Value") ||
                !(response.Results["Value"] is string configuredValue) ||
                string.IsNullOrWhiteSpace(configuredValue))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Required CRM configuration is unavailable: " + schemaName,
                    plugin.Context.CorrelationId);
            }
            return configuredValue.Trim();
        }
        public static Guid ReadRequiredGuid(PluginContext plugin, string schemaName)
        {
            string configuredValue = ReadRequiredValue(plugin, schemaName);
            if (!Guid.TryParse(configuredValue, out Guid configuredId) || configuredId == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid CRM identity configuration: " + schemaName,
                    plugin.Context.CorrelationId);
            }
            return configuredId;
        }
        public static decimal ReadRequiredDecimal(PluginContext plugin, string schemaName)
        {
            string configuredValue = ReadRequiredValue(plugin, schemaName);

            // Numeric policies must be independent of the user's regional settings.
            NumberStyles numberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

            if (!decimal.TryParse(configuredValue, numberStyles,
                CultureInfo.InvariantCulture, out decimal configuredNumber))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid CRM numeric configuration: " + schemaName,
                    plugin.Context.CorrelationId);
            }
            return configuredNumber;
        }
        public static int ReadRequiredInteger(PluginContext plugin, string schemaName)
        {
            string configuredValue = ReadRequiredValue(plugin, schemaName);

            if (!int.TryParse(configuredValue, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int configuredNumber))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid CRM integer configuration: " + schemaName,
                    plugin.Context.CorrelationId);
            }
            return configuredNumber;
        }
    }
}