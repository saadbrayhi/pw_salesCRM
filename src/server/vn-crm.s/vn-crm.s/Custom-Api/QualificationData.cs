using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;

namespace vn_crm.s.CustomApi
{
    internal sealed class QualificationData
    {
        public EntityReference Lead { get; private set; }
        public string ExpectedRowVersion { get; private set; }
        public string OpportunityName { get; private set; }
        public DateTime ExpectedCloseDate { get; private set; }
        public Guid? ExistingAccountId { get; private set; }
        public Guid? ExistingContactId { get; private set; }
        private QualificationData() {}
        public static EntityReference ReadBoundLead(IPluginExecutionContext context)
        {
            if (!context.InputParameters.Contains(CrmConstants.Parameters.Target) ||
                !(context.InputParameters[CrmConstants.Parameters.Target] is EntityReference lead) ||
                lead.LogicalName != CrmConstants.Tables.Lead || lead.Id == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM002",
                    "A valid bound Lead is required.",
                    context.CorrelationId);
            }

            return lead;
        }

        public static QualificationData ReadFirstAttempt(IPluginExecutionContext context, EntityReference lead,
            Guid? accountId, Guid? contactId)
        {
            Guid correlationId = context.CorrelationId;
            ParameterCollection parameters = context.InputParameters;

            string name = parameters.Contains(CrmConstants.Parameters.OpportunityName)
                ? parameters[CrmConstants.Parameters.OpportunityName] as string : null;

            if (string.IsNullOrWhiteSpace(name))
            {
                throw CrmExeption.Create(
                    "CRM002",
                    "Opportunity name is required.",
                    correlationId);
            }

            if (!parameters.Contains(CrmConstants.Parameters.ExpectedCloseDate) ||
                !(parameters[CrmConstants.Parameters.ExpectedCloseDate] is DateTime closeDate) ||
                closeDate.Date < DateTime.UtcNow.Date)
            {
                throw CrmExeption.Create(
                    "CRM002",
                    "Expected Close Date must be today or later (UTC).",
                    correlationId);
            }

            string suppliedVersion = parameters.Contains(CrmConstants.Parameters.ExpectedRowVersion)
                ? parameters[CrmConstants.Parameters.ExpectedRowVersion] as string : null;

            string expectedVersion = TransactionCoordinator.NormalizeRowVersion(suppliedVersion, correlationId);

            return new QualificationData
            {
                Lead = lead,
                ExpectedRowVersion = expectedVersion,
                OpportunityName = name.Trim(),
                ExpectedCloseDate = DateTime.SpecifyKind(closeDate.Date, DateTimeKind.Utc),
                ExistingAccountId = accountId,
                ExistingContactId = contactId
            };
        }

        public static void ReadCustomerSelection(ParameterCollection parameters, Guid correlationId, ITracingService tracing,
            out Guid? accountId, out Guid? contactId)
        {
            accountId = ReadOptionalGuid(parameters, CrmConstants.Parameters.ExistingAccountId, correlationId, tracing);
            contactId = ReadOptionalGuid(parameters, CrmConstants.Parameters.ExistingContactId, correlationId, tracing);

            if (!accountId.HasValue && contactId.HasValue)
                throw CrmExeption.Create("CRM003", "Select an Account when reusing an existing Contact.", correlationId);
        }

        private static Guid? ReadOptionalGuid(ParameterCollection parameters, string parameterName, Guid correlationId,
            ITracingService tracing)
        {
            bool present = parameters.TryGetValue(parameterName, out object value);
            string shape = !present ? "absent" : value == null ? "null" :
                value is Guid id ? (id == Guid.Empty ? "empty Guid" : "Guid supplied") : value.GetType().Name;
            tracing?.Trace("EXT10 optional parameter {0}: {1}. CorrelationId: {2}", parameterName, shape, correlationId);

            if (value == null)
                return null;

#if EXT10_DEV_EMPTY_GUID_COMPATIBILITY
            // DEV deviation from BRD §7.1. Dataverse binds omitted and null GUIDs as Guid.Empty.
            if (value is Guid optionalId && optionalId == Guid.Empty)
            {
                tracing?.Trace("EXT10 DEV compatibility treats {0} as absent. CorrelationId: {1}",
                    parameterName, correlationId);
                return null;
            }
#endif

            if (!(value is Guid recordId) || recordId == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM003",
                    "Invalid customer selection: " + parameterName,
                    correlationId);
            }

            return recordId;
        }
        public void ValidateFirstAttemptLead(Entity savedLead, Guid correlationId, bool validateRowVersion = true)
        {
            if (savedLead == null || savedLead.LogicalName != CrmConstants.Tables.Lead || savedLead.Id != Lead.Id)
            {
                throw CrmExeption.Create(
                    "CRM002",
                    "The qualification Lead is unavailable.",
                    correlationId);
            }

            OptionSetValue state = savedLead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode);
            OptionSetValue status = savedLead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StatusCode);

            if (state == null || status == null)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Lead lifecycle state is unavailable.",
                    correlationId);
            }
            if (validateRowVersion)
                TransactionCoordinator.ValidateRowVersion(savedLead, ExpectedRowVersion, correlationId);

            LeadRules.ValidateOpenFields(
                savedLead.GetAttributeValue<string>(CrmConstants.Fields.Name),
                savedLead.GetAttributeValue<string>(CrmConstants.Fields.LastName),
                savedLead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Source)?.Value,
                savedLead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.Rating)?.Value,
                savedLead.GetAttributeValue<string>(CrmConstants.Fields.Email),
                savedLead.GetAttributeValue<string>(CrmConstants.Fields.Phone),
                savedLead.GetAttributeValue<DateTime?>(CrmConstants.Fields.NextFollowUpDate),
                savedLead.GetAttributeValue<Money>(CrmConstants.Fields.Budget)?.Value,
                correlationId);

            LeadRules.ValidateQualification(
                state.Value,
                status.Value,
                savedLead.GetAttributeValue<string>(CrmConstants.Fields.CompanyName),
                savedLead.GetAttributeValue<string>(CrmConstants.Fields.Need),
                savedLead.GetAttributeValue<string>(CrmConstants.Fields.NextStep),
                correlationId);
        }

        // Construct record payloads without executing database mutations.
        public static Entity BuildAccount(Entity savedLead, EntityReference owner, EntityReference baseCurrency)
        {
            return new Entity(CrmConstants.Tables.Account)
            {
                [CrmConstants.Fields.NativeName] =
                    savedLead.GetAttributeValue<string>(CrmConstants.Fields.CompanyName),

                [CrmConstants.Fields.AccountType] =
                    new OptionSetValue(CrmConstants.AccountType.Prospect),

                [CrmConstants.Fields.OwnerId] = owner,
                [CrmConstants.Fields.TransactionCurrencyId] = baseCurrency
            };
        }
        public static Entity BuildContact(Entity savedLead, EntityReference account, EntityReference owner)
        {
            string email = savedLead.GetAttributeValue<string>(CrmConstants.Fields.Email);
            string phone = savedLead.GetAttributeValue<string>(CrmConstants.Fields.Phone);

            int preferredMethod = string.IsNullOrWhiteSpace(email)
                ? CrmConstants.PreferredMethod.Phone
                : CrmConstants.PreferredMethod.Email;

            Entity contact = new Entity(CrmConstants.Tables.Contact)
            {
                [CrmConstants.Fields.NativeLastName] =
                    savedLead.GetAttributeValue<string>(CrmConstants.Fields.LastName),

                [CrmConstants.Fields.NativeParentCustomer] = account,
                [CrmConstants.Fields.OwnerId] = owner,

                [CrmConstants.Fields.PreferredMethod] =
                    new OptionSetValue(preferredMethod),

                [CrmConstants.Fields.DoNotContact] = false
            };

            CopyIfPresent(savedLead, CrmConstants.Fields.FirstName, contact, CrmConstants.Fields.NativeFirstName);

            if (!string.IsNullOrWhiteSpace(email))
                contact[CrmConstants.Fields.NativeEmail] = email;

            if (!string.IsNullOrWhiteSpace(phone))
                contact[CrmConstants.Fields.NativeMobilePhone] = phone;

            return contact;
        }

        public Guid GetCreatedRecordId(IPluginExecutionContext root, string table)
        {
            if (root.OrganizationId == Guid.Empty || root.CorrelationId == Guid.Empty)
                throw CrmExeption.Create("CRM006", "EXT10 invocation identity is unavailable.", root.CorrelationId);

            // This identifies an expected record. It never proves authorization.
            string key = $"EXT10:v1:{root.OrganizationId:N}:{root.CorrelationId:N}:{Lead.Id:N}:{table}";
            using (SHA256 hash = SHA256.Create())
            {
                byte[] digest = hash.ComputeHash(Encoding.UTF8.GetBytes(key));
                byte[] id = new byte[16];
                Array.Copy(digest, id, id.Length);
                return new Guid(id);
            }
        }

        public Entity BuildOpportunity(Entity savedLead, EntityReference account, EntityReference contact,
            EntityReference owner, EntityReference baseCurrency, Guid correlationId)
        {
            Entity opportunity = new Entity(CrmConstants.Tables.Opportunity)
            {
                [CrmConstants.Fields.Name] = OpportunityName,
                [CrmConstants.Fields.Account] = account,
                [CrmConstants.Fields.PrimaryContact] = contact,
                [CrmConstants.Fields.OriginatingLead] = Lead,
                [CrmConstants.Fields.OwnerId] = owner,
                [CrmConstants.Fields.TransactionCurrencyId] = baseCurrency,

                [CrmConstants.Fields.StateCode] =
                    new OptionSetValue(CrmConstants.RecordState.Active),

                [CrmConstants.Fields.StatusCode] =
                    new OptionSetValue(CrmConstants.OpportunityStatus.Open),

                [CrmConstants.Fields.Stage] =
                    new OptionSetValue(CrmConstants.OpportunityStage.Qualify),

                [CrmConstants.Fields.Probability] =
                    OpportunityRules.GetProbability(CrmConstants.OpportunityStage.Qualify, correlationId),

                [CrmConstants.Fields.ExpectedCloseDate] = ExpectedCloseDate,
                [CrmConstants.Fields.Total] = new Money(0m),
                [CrmConstants.Fields.MaxDiscount] = 0m,
                [CrmConstants.Fields.CommandSequence] = 0
            };

            CopyIfPresent(savedLead, CrmConstants.Fields.Need, opportunity, CrmConstants.Fields.Need);
            CopyIfPresent(savedLead, CrmConstants.Fields.NextStep, opportunity, CrmConstants.Fields.NextStep);
            CopyIfPresent(savedLead, CrmConstants.Fields.NextFollowUpDate, opportunity, CrmConstants.Fields.NextFollowUpDate);
            CopyIfPresent(savedLead, CrmConstants.Fields.Budget, opportunity, CrmConstants.Fields.Budget);
            CopyIfPresent(savedLead, CrmConstants.Fields.BuyingTargetDate, opportunity, CrmConstants.Fields.BuyingTargetDate);
            opportunity[CrmConstants.Fields.ProcessId] = Guid.Empty;

            return opportunity;
        }

        public Entity BuildQualifiedLeadUpdate(EntityReference account, EntityReference contact, EntityReference opportunity, DateTime utcNow)
        {
            return new Entity(CrmConstants.Tables.Lead, Lead.Id)
            {
                RowVersion = ExpectedRowVersion,

                [CrmConstants.Fields.Account] = account,
                [CrmConstants.Fields.Contact] = contact,
                [CrmConstants.Fields.Opportunity] = opportunity,
                [CrmConstants.Fields.QualifiedOn] = utcNow,

                [CrmConstants.Fields.StateCode] =
                    new OptionSetValue(CrmConstants.RecordState.Inactive),

                [CrmConstants.Fields.StatusCode] =
                    new OptionSetValue(CrmConstants.LeadStatus.Qualified)
            };
        }

        private static void CopyIfPresent(Entity source, string sourceAttribute, Entity destination, string destinationAttribute)
        {
            if (source.Attributes.TryGetValue(sourceAttribute, out object value) && value != null)
                destination[destinationAttribute] = value;
        }
    }
}