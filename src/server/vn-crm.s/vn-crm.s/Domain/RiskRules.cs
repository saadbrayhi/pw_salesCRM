
using System;
using System.Collections.Generic;

namespace vn_crm.s.Domain
{
    internal static class RiskRules
    {
        internal sealed class RiskResult
        {
            public bool IsAtRisk { get; }
            public bool DataUnavailable { get; }
            public IReadOnlyList<string> Reasons { get; }
            public RiskResult(bool isAtRisk,bool dataUnavailable, List<string> reasons)
            {
                IsAtRisk = isAtRisk;
                DataUnavailable = dataUnavailable;
                Reasons = reasons.AsReadOnly();
            }
        }
        //  Evaluate all applicable risk reasons
        public static RiskResult Evaluate(bool isOpen,DateTime? expectedCloseDate,
         DateTime? lastProgressOnUtc,  DateTime? nextFollowUpDate,DateTime utcNow,
        int staleDays)
        {
            var reasons = new List<string>();

            // Closed Opportunities have no risk flag
            if (!isOpen)
            {
                return new RiskResult(false, false, reasons);
            }
            DateTime today = utcNow.Date;
            bool dataUnavailable =
            !expectedCloseDate.HasValue ||
            !lastProgressOnUtc.HasValue ||
            !nextFollowUpDate.HasValue;

            if (expectedCloseDate.HasValue && expectedCloseDate.Value.Date < today)
            {
                reasons.Add("Expected close date overdue");
            }

            if (lastProgressOnUtc.HasValue &&
                lastProgressOnUtc.Value < utcNow.AddDays(-staleDays))
            {
                reasons.Add("Stale opportunity");
            }

            if (nextFollowUpDate.HasValue &&
                nextFollowUpDate.Value.Date < today)
            {
                reasons.Add("Next follow-up overdue");
            }

            return new RiskResult(
                reasons.Count > 0,
                dataUnavailable,
                reasons);
        }
    }
}
