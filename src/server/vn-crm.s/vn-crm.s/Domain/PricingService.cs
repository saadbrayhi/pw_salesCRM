
using System;
using System.Collections.Generic;
using vn_crm.s.Common;

namespace vn_crm.s.Domain
{
    internal static class PricingService
    {
        private const decimal MaximumQuantity = 10000m;
        private const decimal MaximumUnitPrice = 1000000m;
        private const decimal MaximumTotal = 1000000000m;
        private const decimal MaximumSupportedDiscount = 30m;

        // Result of a single Line calculation
        internal sealed class LineAmounts
        {
            public decimal Gross { get; }
            public decimal DiscountAmount { get; }
            public decimal Net { get; }

            public LineAmounts(decimal gross, decimal discountAmount, decimal net)
            {
                Gross = gross;
                DiscountAmount = discountAmount;
                Net = net;
            }
        }

        // Financial values retrieved from a saved Line
        internal sealed class SavedLine
        {
            public decimal Net { get; }
            public decimal DiscountPercent { get; }

            public SavedLine(decimal net, decimal discountPercent)
            {
                Net = net;
                DiscountPercent = discountPercent;
            }
        }

        // Result of Opportunity aggregation
        internal sealed class OpportunityAmounts
        {
            public decimal Total { get; }
            public decimal MaxDiscount { get; }

            public OpportunityAmounts(decimal total, decimal maxDiscount)
            {
                Total = total;
                MaxDiscount = maxDiscount;
            }
        }

        // DM07 - Quantity validation
        public static void ValidateQuantity(decimal quantity, Guid correlationId)
        {
            if (quantity <= 0m ||
                quantity > MaximumQuantity ||
                decimal.Round(quantity, 3) != quantity)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Quantity must be positive, at most 10000, with up to three decimal places.",
                    correlationId);
            }
        }

        // DM07 - Discount validation
        public static void ValidateDiscount(decimal discountPercent, decimal configuredMaxDiscount, Guid correlationId)
        {
            if (configuredMaxDiscount < 0m ||
                configuredMaxDiscount > MaximumSupportedDiscount ||
                decimal.Round(configuredMaxDiscount, 2) !=
                    configuredMaxDiscount)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Invalid maximum discount configuration.",
                    correlationId);
            }

            if (discountPercent < 0m ||
                discountPercent > configuredMaxDiscount ||
                decimal.Round(discountPercent, 2) != discountPercent)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Discount exceeds the permitted range or precision.",
                    correlationId);
            }
        }

        // BR17 - Financial rounding
        private static decimal RoundMoney(decimal amount)
        {
            return decimal.Round(
                amount,
                2,
                MidpointRounding.AwayFromZero);
        }

        // BR15 / BR17 - Calculate a new Line
        public static LineAmounts CalculateLine(decimal quantity, decimal snapshotUnitPrice, decimal discountPercent, decimal configuredMaxDiscount, Guid correlationId)
        {
            ValidateQuantity(quantity, correlationId);

            ValidateDiscount(
                discountPercent,
                configuredMaxDiscount,
                correlationId);

            ProductRules.ValidateUnitPrice(
                snapshotUnitPrice,
                correlationId);

            // Protect calculation before persistence
            if (snapshotUnitPrice > MaximumUnitPrice)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Unit Price exceeds the permitted maximum.",
                    correlationId);
            }

            try
            {
                decimal gross = RoundMoney(
                    quantity * snapshotUnitPrice);

                decimal discountAmount = RoundMoney(
                    gross * discountPercent / 100m);

                decimal net = gross - discountAmount;

                if (net > MaximumTotal)
                {
                    throw CrmExeption.Create(
                        "CRM009",
                        "Line Net exceeds the permitted Opportunity Total.",
                        correlationId);
                }

                return new LineAmounts(
                    gross,
                    discountAmount,
                    net);
            }
            catch (OverflowException)
            {
                throw CrmExeption.Create(
                    "CRM009",
                    "Financial calculation overflow.",
                    correlationId);
            }
        }

        // BR17 - Aggregate saved Opportunity Lines
        public static OpportunityAmounts CalculateTotals(IEnumerable<SavedLine> lines, Guid correlationId)
        {
            if (lines == null)
            {
                throw new ArgumentNullException(nameof(lines));
            }

            decimal total = 0m;
            decimal maxDiscount = 0m;

            try
            {
                foreach (SavedLine line in lines)
                {
                    total += line.Net;

                    if (total > MaximumTotal)
                    {
                        throw CrmExeption.Create(
                            "CRM009",
                            "Opportunity Total cannot exceed 1000000000.",
                            correlationId);
                    }

                    if (line.DiscountPercent > maxDiscount)
                    {
                        maxDiscount = line.DiscountPercent;
                    }
                }

                return new OpportunityAmounts(
                    total,
                    maxDiscount);
            }
            catch (OverflowException)
            {
                throw CrmExeption.Create(
                    "CRM009",
                    "Opportunity Total calculation overflow.",
                    correlationId);
            }
        }
    }
}
