using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using vn_crm.s.Common;
using vn_crm.s.Domain;
using vn_crm.s.Infrastructure;

namespace vn_crm.s.Plugins
{
    public sealed class MasterDataValidation : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            PluginContext plugin = new PluginContext(serviceProvider);
            IPluginExecutionContext context = plugin.Context;

            if (context.Stage != 20 || context.Mode != 0)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid master data validation registration.",
                    context.CorrelationId);
            }

            if (context.MessageName != "Create" && context.MessageName != "Update")
                return;

            if (!context.InputParameters.Contains("Target") ||
                !(context.InputParameters["Target"] is Entity target))
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "The master data target is unavailable.",
                    context.CorrelationId);
            }

            bool isCreate = context.MessageName == "Create";
            Entity previousRecord = isCreate ? null : EntitySnapshotHelper.RequirePreImage(context);

            Entity effectiveRecord = isCreate
                ? target
                : EntitySnapshotHelper.MergeAttributes(previousRecord, target);

            switch (target.LogicalName)
            {
                case CrmConstants.Tables.Account:
                    ValidateAccount(plugin, effectiveRecord, previousRecord);
                    break;

                case CrmConstants.Tables.Contact:
                    ValidateContact(plugin, effectiveRecord, previousRecord);
                    break;

                case CrmConstants.Tables.Product:
                    ValidateProduct(plugin, target, effectiveRecord, previousRecord);
                    break;
            }
        }
        private static void ValidateAccount(PluginContext plugin, Entity account, Entity previousRecord)
        {
            Guid correlationId = plugin.Context.CorrelationId;

            CustomerRules.ValidateAccountName(
                account.GetAttributeValue<string>("name"), correlationId);

            OptionSetValue accountType = account.GetAttributeValue<OptionSetValue>("vn_accounttype");

            if (accountType == null)
            {
                throw CrmExeption.Create(
                    "CRM003",
                    "Account classification is required.",
                    correlationId);
            }

            CustomerRules.ValidateAccountType(accountType.Value, correlationId);

            EntityReference primaryContact = account.GetAttributeValue<EntityReference>("primarycontactid");

            if (primaryContact != null)
            {
                Entity contact = plugin.Service.Retrieve(
                    CrmConstants.Tables.Contact,
                    primaryContact.Id,
                    new ColumnSet("parentcustomerid"));

                EntityReference parentAccount = contact.GetAttributeValue<EntityReference>("parentcustomerid");

                if (primaryContact.LogicalName != CrmConstants.Tables.Contact ||
                    parentAccount == null ||
                    parentAccount.LogicalName != CrmConstants.Tables.Account ||
                    parentAccount.Id != account.Id)
                {
                    throw CrmExeption.Create(
                        "CRM004",
                        "Primary Contact must belong to this Account.",
                        correlationId);
                }
            }

            ValidateCustomerDeactivation(plugin, account, previousRecord, "vn_account");
        }

        private static void ValidateContact(PluginContext plugin, Entity contact, Entity previousRecord)
        {
            Guid correlationId = plugin.Context.CorrelationId;

            string lastName = contact.GetAttributeValue<string>("lastname");
            string email = contact.GetAttributeValue<string>("emailaddress1");
            string phone = contact.GetAttributeValue<string>("mobilephone");

            CustomerRules.ValidateContactName(lastName, correlationId);
            CustomerRules.ValidateContactability(email, phone, correlationId);

            OptionSetValue preferredMethod = contact.GetAttributeValue<OptionSetValue>("vn_preferredmethod");

            if (preferredMethod == null)
            {
                throw CrmExeption.Create(
                    "CRM003",
                    "Preferred contact method is required.",
                    correlationId);
            }

            CustomerRules.ValidatePreferredMethod(preferredMethod.Value, email, phone, correlationId);

            EntityReference parentAccount = contact.GetAttributeValue<EntityReference>("parentcustomerid");

            if (parentAccount == null || parentAccount.LogicalName != CrmConstants.Tables.Account)
            {
                throw CrmExeption.Create(
                    "CRM004",
                    "Contact must belong to an Account.",
                    correlationId);
            }

            if (previousRecord != null &&
                EntitySnapshotHelper.HasLookupChanged(previousRecord, contact, "parentcustomerid"))
            {
                throw CrmExeption.Create(
                    "CRM004",
                    "The Contact's parent Account cannot be changed.",
                    correlationId);
            }

            // New Contacts must belong to an active Account.
            if (previousRecord == null)
            {
                Entity account = plugin.Service.Retrieve(
                    CrmConstants.Tables.Account,
                    parentAccount.Id,
                    new ColumnSet("statecode"));

                OptionSetValue accountState = account.GetAttributeValue<OptionSetValue>("statecode");

                if (accountState == null || accountState.Value != 0)
                {
                    throw CrmExeption.Create(
                        "CRM003",
                        "An active Account is required.",
                        correlationId);
                }
            }

            ValidateCustomerDeactivation(plugin, contact, previousRecord, "vn_primarycontact");
        }

        private static void ValidateProduct(PluginContext plugin, Entity target, Entity product, Entity previousRecord)
        {
            Guid correlationId = plugin.Context.CorrelationId;

            string normalizedSku = ProductRules.NormalizeSku(
                product.GetAttributeValue<string>("vn_sku"));

            ProductRules.ValidateName(product.GetAttributeValue<string>("vn_name"), correlationId);
            ProductRules.ValidateSku(normalizedSku, correlationId);
            ProductRules.ValidateDescription(product.GetAttributeValue<string>("vn_description"), correlationId);

            Money unitPrice = product.GetAttributeValue<Money>("vn_unitprice");

            if (unitPrice == null)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Product Unit Price is required.",
                    correlationId);
            }

            ProductRules.ValidateUnitPrice(unitPrice.Value, correlationId);

            if (previousRecord != null)
            {
                string previousSku = previousRecord.GetAttributeValue<string>("vn_sku");

                if (!string.Equals(previousSku, normalizedSku, StringComparison.Ordinal) &&
                    HasRelatedRecords(plugin.Service, CrmConstants.Tables.OpportunityLine, "vn_product", product.Id))
                {
                    throw CrmExeption.Create(
                        "CRM010",
                        "The SKU of a referenced Product cannot be changed.",
                        correlationId);
                }
            }

            if (previousRecord == null || target.Contains("vn_sku"))
                target["vn_sku"] = normalizedSku;

            ValidateProductCurrency(plugin, product);
        }

        private static void ValidateProductCurrency(PluginContext plugin, Entity product)
        {
            Entity organization = plugin.Service.Retrieve(
                "organization",
                plugin.Context.OrganizationId,
                new ColumnSet("basecurrencyid"));

            EntityReference baseCurrency = organization.GetAttributeValue<EntityReference>("basecurrencyid");
            EntityReference productCurrency = product.GetAttributeValue<EntityReference>("transactioncurrencyid");

            if (baseCurrency == null ||
                productCurrency == null ||
                baseCurrency.Id != productCurrency.Id)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Product must use the environment base currency.",
                    plugin.Context.CorrelationId);
            }
        }

        private static void ValidateCustomerDeactivation(
            PluginContext plugin, Entity customer,
            Entity previousRecord, string opportunityLookup)
        {
            if (previousRecord == null)
                return;

            OptionSetValue previousState = previousRecord.GetAttributeValue<OptionSetValue>("statecode");
            OptionSetValue currentState = customer.GetAttributeValue<OptionSetValue>("statecode");

            if (previousState == null || currentState == null)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Customer state is unavailable.",
                    plugin.Context.CorrelationId);
            }

            if (previousState.Value == currentState.Value || currentState.Value != 1)
                return;

            QueryExpression query = new QueryExpression(CrmConstants.Tables.Opportunity)
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1
            };

            query.Criteria.AddCondition(opportunityLookup, ConditionOperator.Equal, customer.Id);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, CrmConstants.RecordState.Active);

            if (plugin.Service.RetrieveMultiple(query).Entities.Count > 0)
            {
                throw CrmExeption.Create(
                    "CRM017",
                    "A customer referenced by an active Opportunity cannot be deactivated.",
                    plugin.Context.CorrelationId);
            }
        }

        private static bool HasRelatedRecords(
            IOrganizationService service, string tableName,
            string lookupAttribute, Guid recordId)
        {
            QueryExpression query = new QueryExpression(tableName)
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1
            };

            query.Criteria.AddCondition(lookupAttribute, ConditionOperator.Equal, recordId);

            return service.RetrieveMultiple(query).Entities.Count > 0;
        }
    }
}