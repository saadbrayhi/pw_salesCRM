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
                    "PRODUCT_INVALID_NAME",
                    "Product name is required and must not exceed 200 characters.",
                    correlationId);
            }
        }

        public static void ValidateSku(
            string sku, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(sku) ||
                sku.Length > 50 ||
                !Regex.IsMatch(sku, @"\A[A-Z0-9-]+\z"))
            {
                throw CrmExeption.Create(
                    "PRODUCT_INVALID_SKU",
                    "SKU must contain only uppercase letters, digits and hyphens, with a maximum of 50 characters.",
                    correlationId);
            }
        }

        public static void ValidateDescription(
            string description, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(description) ||
                description.Length > 2000)
            {
                throw CrmExeption.Create(
                    "PRODUCT_INVALID_DESCRIPTION",
                    "Product description is required and must not exceed 2000 characters.",
                    correlationId);
            }
        }

        public static void ValidateUnitPrice(
            decimal price, Guid correlationId)
        {
            if (price <= 0m ||
                price > 1000000m ||
                decimal.Round(price, 4) != price)
            {
                throw CrmExeption.Create(
                    "PRODUCT_INVALID_PRICE",
                    "Product price must be positive, not exceed 1000000, and have at most four decimal places.",
                    correlationId);
            }
        }

        public static void ValidateActive(
            int stateCode, Guid correlationId)
        {
            if (stateCode != CrmConstants.RecordState.Active)
            {
                throw CrmExeption.Create(
                    "PRODUCT_INACTIVE",
                    "Only active products can be added to an opportunity.",
                    correlationId);
            }
        }
    }
}