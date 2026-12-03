
using System;
using System.Text.RegularExpressions;
using vn_crm.s.Common;

namespace vn_crm.s.Domain
{
    internal static class ProductRules
    {
        public static string NormalizeSku(string sku)
        {
            return sku?.Trim().ToUpperInvariant();
        }

        public static void ValidateName(
            string name, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(name) ||
                name.Length > 200)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Product name is required and must not exceed 200 characters.",
                    correlationId);
            }
        }

        public static void ValidateSku(
            string sku, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(sku) ||
                !Regex.IsMatch(sku, @"\A[A-Z0-9-]+\z"))
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "SKU must contain only uppercase letters, digits and hyphens.",
                    correlationId);
            }
        }

        public static void ValidateDescription(
            string description, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(description))
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Product description is required.",
                    correlationId);
            }
        }

        public static void ValidateUnitPrice(
            decimal? price, Guid correlationId)
        {
            if (!price.HasValue ||
                price.Value <= 0m ||
                price.Value > 1000000m ||
                decimal.Round(price.Value, 4) != price.Value)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Product price is required, must be positive, not exceed 1000000, and have at most four decimal places.",
                    correlationId);
            }
        }

        public static void ValidateActive(
            int stateCode, Guid correlationId)
        {
            if (stateCode != CrmConstants.RecordState.Active)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Only active products can be added to an opportunity.",
                    correlationId);
            }
        }
    }
}
