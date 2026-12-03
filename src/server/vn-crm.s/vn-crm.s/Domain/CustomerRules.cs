using System;
using vn_crm.s.Common;

namespace vn_crm.s.Domain
{
    internal static class CustomerRules
    {
        public static void ValidateAccountName(
            string name, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw CrmExeption.Create(
                    "ACCOUNT_INVALID_NAME",
                    "Account name is required.",
                    correlationId);
            }
        }

        public static void ValidateAccountType(
            int accountType, Guid correlationId)
        {
            if (accountType != 100000000 &&
                accountType != 100000001 &&
                accountType != 100000002)
            {
                throw CrmExeption.Create(
                    "ACCOUNT_INVALID_TYPE",
                    "Invalid account classification.",
                    correlationId);
            }
        }

        public static void ValidateContactName(
            string lastName, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(lastName))
            {
                throw CrmExeption.Create(
                    "CONTACT_INVALID_NAME",
                    "Contact last name is required.",
                    correlationId);
            }
        }

        public static void ValidateContactability(
            string email,
            string phone,
            Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(email) &&
                string.IsNullOrWhiteSpace(phone))
            {
                throw CrmExeption.Create(
                    "CONTACT_MISSING_CONTACTABILITY",
                    "Contact must have an email or phone number.",
                    correlationId);
            }
        }

        public static void ValidatePreferredMethod(
            int preferredMethod,
            string email,
            string phone,
            Guid correlationId)
        {
            switch (preferredMethod)
            {
                case 100000000: // Email
                    if (string.IsNullOrWhiteSpace(email))
                    {
                        throw CrmExeption.Create(
                            "CONTACT_EMAIL_REQUIRED",
                            "Email is required when Email is the preferred method.",
                            correlationId);
                    }
                    break;

                case 100000001: // Phone
                    if (string.IsNullOrWhiteSpace(phone))
                    {
                        throw CrmExeption.Create(
                            "CONTACT_PHONE_REQUIRED",
                            "Phone is required when Phone is the preferred method.",
                            correlationId);
                    }
                    break;

                default:
                    throw CrmExeption.Create(
                        "CONTACT_INVALID_METHOD",
                        "Invalid preferred contact method.",
                        correlationId);
            }
        }
    }
}