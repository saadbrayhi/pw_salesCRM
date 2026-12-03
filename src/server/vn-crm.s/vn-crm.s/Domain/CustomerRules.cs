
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
                    "CRM003",
                    "Account name is required.",
                    correlationId);
            }
        }

        public static void ValidateAccountType(
            int? accountType, Guid correlationId)
        {
            if (!accountType.HasValue)
            {
                throw CrmExeption.Create(
                    "CRM003",
                    "Account Type is required.",
                    correlationId);
            }
        }

        public static void ValidateContactName(
            string lastName, Guid correlationId)
        {
            if (string.IsNullOrWhiteSpace(lastName))
            {
                throw CrmExeption.Create(
                    "CRM003",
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
                    "CRM003",
                    "Contact must have an email or phone number.",
                    correlationId);
            }
        }

        public static void ValidatePreferredMethod(
            int? preferredMethod,
            string email,
            string phone,
            Guid correlationId)
        {
            switch (preferredMethod)
            {
                case CrmConstants.PreferredMethod.Email:
                    if (string.IsNullOrWhiteSpace(email))
                    {
                        throw CrmExeption.Create(
                            "CRM003",
                            "Email is required when Email is the preferred method.",
                            correlationId);
                    }
                    break;

                case CrmConstants.PreferredMethod.Phone:
                    if (string.IsNullOrWhiteSpace(phone))
                    {
                        throw CrmExeption.Create(
                            "CRM003",
                            "Phone is required when Phone is the preferred method.",
                            correlationId);
                    }
                    break;

                default:
                    throw CrmExeption.Create(
                        "CRM003",
                        "A valid preferred contact method is required.",
                        correlationId);
            }
        }
    }
}
