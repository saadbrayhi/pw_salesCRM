
using System;
using System.Net.Mail;
using System.Text.RegularExpressions;
using vn_crm.s.Common;

namespace vn_crm.s.Domain
{
    internal static class LeadRules
    {
        private const int LegacyActiveStatus = 1;

        public static bool IsLegacyActiveStatus(int stateCode, int statusReason)
        {
            return stateCode == CrmConstants.RecordState.Active && statusReason == LegacyActiveStatus;
        }

        public static void ValidateLegacyNewDestination(int stateCode, int statusReason, Guid correlationId)
        {
            if (stateCode != CrmConstants.RecordState.Active || statusReason != CrmConstants.LeadStatus.New)
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "A legacy Active Lead must be saved as Active/New before changing its status.",
                    correlationId);
            }
        }

        // BR01 - Capture and ordinary Open Lead validation
        public static void ValidateOpenFields(string topic, string lastName, int? source, int? rating, string email, string phone, DateTime? nextFollowUpDate, decimal? budget, Guid correlationId)
        {
            RequireText(
                topic, "Topic", "CRM001", correlationId);
            RequireText(
                lastName, "Last Name", "CRM001", correlationId);

            if (!source.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Lead Source is required.",
                    correlationId);
            }

            if (!rating.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Lead Rating is required.",
                    correlationId);
            }

            ValidateContactability(
                email, phone, correlationId);

            if (!nextFollowUpDate.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Next follow-up date is required.",
                    correlationId);
            }
            if (budget.HasValue && budget.Value < 0m)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Budget cannot be negative.",
                    correlationId);
            }
        }
        public static void ValidateContactability(string email, string phone, Guid correlationId)
        {
            bool hasEmail = !string.IsNullOrWhiteSpace(email);
            bool hasPhone = !string.IsNullOrWhiteSpace(phone);

            if (!hasEmail && !hasPhone)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Lead must have an email or phone number.",
                    correlationId);
            }

            if (hasEmail)
            {
                string value = email.Trim();

                try
                {
                    var address = new MailAddress(value);

                    if (!string.Equals(
                        address.Address,
                        value,
                        StringComparison.Ordinal))
                    {
                        throw new FormatException();
                    }
                }
                catch (FormatException)
                {
                    throw CrmExeption.Create(
                        "CRM001",
                        "Invalid Lead email format.",
                        correlationId);
                }
            }

            if (hasPhone)
            {
                string value = phone.Trim();

                if (!Regex.IsMatch(value, @"\A\+?[0-9(). -]+\z") ||
                    !Regex.IsMatch(value, @"[0-9]"))
                {
                    throw CrmExeption.Create(
                        "CRM001",
                        "Invalid Lead phone format.",
                        correlationId);
                }
            }
        }

        //  - Eligible Open Lead
        public static void ValidateOpenState(int stateCode, int statusReason, Guid correlationId)
        {
            if (stateCode != CrmConstants.RecordState.Active ||
                (statusReason != CrmConstants.LeadStatus.New &&
                 statusReason != CrmConstants.LeadStatus.Contacted))
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "The Lead must be open.",
                    correlationId);
            }
        }

        // Mark Contacted
        public static void ValidateContacted(string nextStep, DateTime? nextFollowUpDate, Guid correlationId)
        {
            RequireText(
                nextStep, "Next Step", "CRM001", correlationId);

            if (!nextFollowUpDate.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Next follow-up date is required.",
                    correlationId);
            }
        }

        // Additional qualification requirements
        public static void ValidateQualification(int stateCode, int statusReason, string companyName, string need, string nextStep, Guid correlationId)
        {
            ValidateOpenState(
                stateCode, statusReason, correlationId);

            if (statusReason != CrmConstants.LeadStatus.Contacted)
            {
                throw CrmExeption.Create(
                    "CRM002",
                    "Only Contacted Leads can be qualified.",
                    correlationId);
            }

            RequireText(
                companyName, "Company Name", "CRM002", correlationId);

            RequireText(
                need, "Business Need", "CRM002", correlationId);

            RequireText(
                nextStep, "Next Step", "CRM002", correlationId);
        }

        // Disqualification
        public static void ValidateDisqualification(int stateCode, int statusReason, Guid leadId, int? reason, string comments, Guid? duplicateOf, Guid correlationId)
        {
            ValidateOpenState(
                stateCode, statusReason, correlationId);

            if (!reason.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Disqualification reason is required.",
                    correlationId);
            }

            if (reason != CrmConstants.LeadDisqualificationReason.NoFit &&
                reason != CrmConstants.LeadDisqualificationReason.NoBudget &&
                reason != CrmConstants.LeadDisqualificationReason.NoResponse &&
                reason != CrmConstants.LeadDisqualificationReason.Duplicate)
            {
                throw CrmExeption.Create("CRM001", "Invalid disqualification reason.", correlationId);
            }

            RequireText(
                comments,
                "Disqualification Comments",
                "CRM001",
                correlationId);

            if (reason ==
                CrmConstants.LeadDisqualificationReason.Duplicate &&
                !duplicateOf.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "A duplicate Lead reference is required.",
                    correlationId);
            }

            if (duplicateOf.HasValue &&
                (duplicateOf.Value == Guid.Empty ||
                 duplicateOf.Value == leadId))
            {
                throw CrmExeption.Create(
                    "CRM001",
                    "Invalid duplicate Lead reference.",
                    correlationId);
            }
        }

        // Shared helper for required text fields
        private static void RequireText(string value, string fieldName, string errorCode, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw CrmExeption.Create(
                    errorCode,
                    fieldName + " is required.",
                    correlationId);
            }
        }
    }
}
