
using System;
using vn_crm.s.Common;

namespace vn_crm.s.Domain
{
    internal static class OpportunityRules
    {
        // BR11 - Opportunity must be Open
        public static void ValidateOpenState(
            int stateCode,
            int statusReason,
            Guid correlationId)
        {
            if (stateCode != CrmConstants.RecordState.Active ||
                statusReason != CrmConstants.OpportunityStatus.Open)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The Opportunity must be open.",
                    correlationId);
            }
        }

        // BR11 - Adjacent forward transitions
        public static int GetNextStage(
            int currentStage,
            Guid correlationId)
        {
            switch (currentStage)
            {
                case CrmConstants.OpportunityStage.Qualify:
                    return CrmConstants.OpportunityStage.Develop;

                case CrmConstants.OpportunityStage.Develop:
                    return CrmConstants.OpportunityStage.Propose;

                case CrmConstants.OpportunityStage.Propose:
                    return CrmConstants.OpportunityStage.Close;

                default:
                    throw CrmExeption.Create(
                        "CRM006",
                        "No further stage advancement is allowed.",
                        correlationId);
            }
        }

        public static void ValidateTransition(
            int currentStage,
            int targetStage,
            Guid correlationId)
        {
            if (GetNextStage(currentStage, correlationId) != targetStage)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Only adjacent forward transitions are allowed.",
                    correlationId);
            }
        }

        // BR13 - Server-derived probability
        public static int GetProbability(
            int stage,
            Guid correlationId)
        {
            switch (stage)
            {
                case CrmConstants.OpportunityStage.Qualify:
                    return 10;

                case CrmConstants.OpportunityStage.Develop:
                    return 30;

                case CrmConstants.OpportunityStage.Propose:
                    return 60;

                case CrmConstants.OpportunityStage.Close:
                    return 90;

                default:
                    throw CrmExeption.Create(
                        "CRM006",
                        "Invalid Opportunity stage.",
                        correlationId);
            }
        }

        // BR12 - Cumulative stage readiness
        public static void ValidateStageReadiness(
            int targetStage,
            string need,
            string decisionMaker,
            string nextStep,
            bool hasActiveMatchingCustomer,
            bool hasPositiveLine,
            decimal total,
            string proposalSummary,
            DateTime? expectedCloseDate,
            Guid correlationId)
        {
            if (targetStage != CrmConstants.OpportunityStage.Develop &&
                targetStage != CrmConstants.OpportunityStage.Propose &&
                targetStage != CrmConstants.OpportunityStage.Close)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid target stage.",
                    correlationId);
            }

            // Develop prerequisites
            RequireText(need, "Business Need", correlationId);

            RequireText(
                decisionMaker, "Decision-Maker", correlationId);

            RequireText(
                nextStep, "Next Step", correlationId);

            if (!hasActiveMatchingCustomer)
            {
                throw CrmExeption.Create(
                    "CRM004",
                    "An active matching Account and Contact are required.",
                    correlationId);
            }

            // Propose and Close prerequisites
            if (targetStage == CrmConstants.OpportunityStage.Propose ||
                targetStage == CrmConstants.OpportunityStage.Close)
            {
                if (!hasPositiveLine || total <= 0m)
                {
                    throw CrmExeption.Create(
                        "CRM007",
                        "A positive Line and Total are required.",
                        correlationId);
                }

                RequireText(
                    proposalSummary,
                    "Proposal Summary",
                    correlationId);
            }

            // Additional Close prerequisites
            if (targetStage == CrmConstants.OpportunityStage.Close)
            {
                if (!expectedCloseDate.HasValue)
                {
                    throw CrmExeption.Create(
                        "CRM007",
                        "Expected Close Date is required.",
                        correlationId);
                }
            }
        }

        // BR22 / BR23 - Actual Close Date
        public static void ValidateActualCloseDate(
            DateTime? actualCloseDate,
            DateTime createdOnUtc,
            DateTime utcNow,
            Guid correlationId)
        {
            if (!actualCloseDate.HasValue ||
                actualCloseDate.Value.Date < createdOnUtc.Date ||
                actualCloseDate.Value.Date > utcNow.Date)
            {
                throw CrmExeption.Create(
                    "CRM014",
                    "Actual Close Date must be between Created On and UTC Today.",
                    correlationId);
            }
        }

        // BR22 - Won eligibility
        public static void ValidateWon(
            int stateCode,
            int statusReason,
            int currentStage,
            bool hasPositiveLine,
            decimal total,
            string closeComments,
            DateTime? actualCloseDate,
            DateTime createdOnUtc,
            DateTime utcNow,
            bool approvalRequired,
            bool hasValidCurrentApproval,
            Guid correlationId)
        {
            ValidateOpenState(
                stateCode, statusReason, correlationId);

            if (currentStage != CrmConstants.OpportunityStage.Close)
            {
                throw CrmExeption.Create(
                    "CRM014",
                    "Won is allowed only from the Close stage.",
                    correlationId);
            }

            if (!hasPositiveLine || total <= 0m)
            {
                throw CrmExeption.Create(
                    "CRM014",
                    "Won requires a positive Line and Total.",
                    correlationId);
            }

            ValidateCloseComments(
                closeComments, correlationId);

            ValidateActualCloseDate(
                actualCloseDate,
                createdOnUtc,
                utcNow,
                correlationId);

            if (approvalRequired && !hasValidCurrentApproval)
            {
                throw CrmExeption.Create(
                    "CRM012",
                    "A valid current Approved Request is required.",
                    correlationId);
            }
        }

        // BR23 - Lost eligibility
        public static void ValidateLost(
            int stateCode,
            int statusReason,
            int? lossReason,
            string closeComments,
            DateTime? actualCloseDate,
            DateTime createdOnUtc,
            DateTime utcNow,
            Guid correlationId)
        {
            ValidateOpenState(
                stateCode, statusReason, correlationId);

            switch (lossReason)
            {
                case CrmConstants.LossReason.Price:
                case CrmConstants.LossReason.Timing:
                case CrmConstants.LossReason.Competitor:
                case CrmConstants.LossReason.NoBudget:
                case CrmConstants.LossReason.NoDecision:
                case CrmConstants.LossReason.Other:
                    break;

                default:
                    throw CrmExeption.Create(
                        "CRM014",
                        "A valid loss reason is required.",
                        correlationId);
            }

            ValidateCloseComments(
                closeComments, correlationId);

            ValidateActualCloseDate(
                actualCloseDate,
                createdOnUtc,
                utcNow,
                correlationId);
        }

        private static void RequireText(
            string value,
            string fieldName,
            Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw CrmExeption.Create(
                    "CRM007",
                    fieldName + " is required.",
                    correlationId);
            }
        }

        private static void ValidateCloseComments(
            string comments,
            Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(comments))
            {
                throw CrmExeption.Create(
                    "CRM014",
                    "Close comments are required.",
                    correlationId);
            }
        }
    }
}
