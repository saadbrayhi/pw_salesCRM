using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Crm.Sdk.Messages;
using vn_crm.s.Common;
using vn_crm.s.Infrastructure;
using vn_crm.s.Security;
using Microsoft.Xrm.Sdk.Metadata;

namespace vn_crm.s.CustomApi
{
    public sealed class QualifyLead : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            PluginContext plugin = new PluginContext(serviceProvider);
            try
            {
                ExecuteQualification(plugin);
            }
            catch (Exception error)
            {
                InvalidPluginExecutionException failure = CrmExeption.FromApiFailure(error, plugin.Context.CorrelationId,
                    plugin.Tracing, "The Lead could not be qualified. Refresh the Lead to check its current status.");
                plugin.Tracing.Trace("EXT10 aborted. {0}", failure.Message);
                throw failure;
            }
        }

        private static void ExecuteQualification(PluginContext plugin)
        {
            IPluginExecutionContext context = plugin.Context;
            ITracingService tracing = plugin.Tracing;
            tracing.Trace("EXT10 start. Stage: {0}; mode: {1}; in transaction: {2}; caller context: {3}; CorrelationId: {4}",
                context.Stage, context.Mode, context.IsInTransaction, context.UserId == context.InitiatingUserId, context.CorrelationId);
            ValidateExecutionContext(context);
            tracing.Trace("EXT10 authorizing initiating caller.");
            CallerAuthorization.RejectTechnicalSalesCaller(plugin);

            EntityReference leadReference = QualificationData.ReadBoundLead(context);

            IOrganizationService callerService =
                CallerAuthorization.GetInitiatingUserService(plugin);

            tracing.Trace("EXT10 reading Lead and authorizing access.");
            Entity savedLead = RetrieveLead(callerService, leadReference.Id);
            AuthorizeQualification(plugin, savedLead);

            QualificationData.ReadCustomerSelection(context.InputParameters, context.CorrelationId, tracing,
                out Guid? accountId, out Guid? contactId);

            if (IsAlreadyQualified(savedLead))
            {
                tracing.Trace("EXT10 verifying saved qualification for readback.");
                ReturnExistingQualification(plugin, savedLead, accountId, contactId);
                return;
            }

            tracing.Trace("EXT10 checking qualification evidence and Lead RowVersion.");
            QualificationData qualification = QualificationData.ReadFirstAttempt(context, leadReference, accountId, contactId);
            qualification.ValidateFirstAttemptLead(savedLead, context.CorrelationId);

            tracing.Trace("EXT10 verifying Lead owner and qualification privileges.");
            EntityReference owner = ValidateLeadOwner(plugin, callerService, savedLead);
            EntityReference ownerBusinessUnit = savedLead.GetAttributeValue<EntityReference>(CrmConstants.Fields.OwningBusinessUnit);
            AuthorizeQualificationPrivileges(plugin, qualification, owner);

            tracing.Trace("EXT10 checking base currency.");
            EntityReference baseCurrency = RetrieveBaseCurrency(plugin, callerService);

            ValidateLeadCurrency(plugin, savedLead, baseCurrency);

            tracing.Trace("EXT10 {0} Account.", accountId.HasValue ? "validating existing" : "creating");
            EntityReference account = ResolveAccount(
                plugin, callerService, qualification, savedLead, owner, baseCurrency);

            tracing.Trace("EXT10 {0} Contact.", contactId.HasValue ? "validating existing" : "creating");
            EntityReference contact = ResolveContact(
                plugin, callerService, qualification, savedLead, account, owner);

            if (!accountId.HasValue)
            {
                tracing.Trace("EXT10 setting Primary Contact on the new Account.");
                SetNewAccountPrimaryContact(callerService, account, contact);
            }

            Entity opportunity = qualification.BuildOpportunity(
                savedLead, account, contact, owner, baseCurrency, context.CorrelationId);

            opportunity.Id = qualification.GetCreatedRecordId(context, CrmConstants.Tables.Opportunity);

            tracing.Trace("EXT10 creating protected Opportunity.");
            EntityReference opportunityReference =
                ProtectedOperationScope.CreateQualifiedOpportunity(plugin, opportunity, ownerBusinessUnit);

            tracing.Trace("EXT10 initializing Opportunity BPF.");
            OpportunityProcessService.CreateInitialInstance(plugin, opportunityReference,
                qualification.GetCreatedRecordId(context, CrmConstants.Tables.OpportunityBpf));

            Entity savedOpportunity = callerService.Retrieve(opportunityReference.LogicalName, opportunityReference.Id,
                new ColumnSet(CrmConstants.Fields.StageEnteredOn));
            DateTime? qualifiedOn = savedOpportunity.GetAttributeValue<DateTime?>(CrmConstants.Fields.StageEnteredOn);
            if (!qualifiedOn.HasValue)
                throw CrmExeption.Create("CRM006", "The initial Opportunity timestamp is unavailable.", context.CorrelationId);

            Entity leadUpdate = qualification.BuildQualifiedLeadUpdate(
                account, contact, opportunityReference, qualifiedOn.Value);

            tracing.Trace("EXT10 completing protected Lead Update with IfRowVersionMatches.");
            ProtectedOperationScope.CompleteLeadQualification(plugin, leadUpdate, ownerBusinessUnit);

            SetResponse(
                context, account.Id, contact.Id, opportunityReference.Id, false);

            plugin.Tracing.Trace(
                "EXT10 qualification completed. CorrelationId: {0}",
                context.CorrelationId);
        }
        private static void ValidateExecutionContext(IPluginExecutionContext context)
        {
            TransactionCoordinator.EnsureTransaction(context);

            if (context.MessageName != CrmConstants.CustomApis.QualifyLead ||
                context.Stage != CrmConstants.Pipeline.MainOperation ||
                context.UserId != context.InitiatingUserId)
            {
                throw CrmExeption.Create(
                    "CRM006",
                    "Invalid qualification execution context.",
                    context.CorrelationId);
            }
        }

        internal static Entity RetrieveLead(IOrganizationService service, Guid leadId)
        {
            return service.Retrieve(
                CrmConstants.Tables.Lead,
                leadId,
                new ColumnSet(
                    CrmConstants.Fields.Name,
                    CrmConstants.Fields.FirstName,
                    CrmConstants.Fields.LastName,
                    CrmConstants.Fields.CompanyName,
                    CrmConstants.Fields.Email,
                    CrmConstants.Fields.Phone,
                    CrmConstants.Fields.Source,
                    CrmConstants.Fields.Rating,
                    CrmConstants.Fields.Need,
                    CrmConstants.Fields.NextStep,
                    CrmConstants.Fields.NextFollowUpDate,
                    CrmConstants.Fields.Budget,
                    CrmConstants.Fields.BuyingTargetDate,
                    CrmConstants.Fields.StateCode,
                    CrmConstants.Fields.StatusCode,
                    CrmConstants.Fields.OwnerId,
                    CrmConstants.Fields.OwningBusinessUnit,
                    CrmConstants.Fields.TransactionCurrencyId,
                    CrmConstants.Fields.Account,
                    CrmConstants.Fields.Contact,
                    CrmConstants.Fields.Opportunity,
                    CrmConstants.Fields.QualifiedOn));
        }
        internal static void AuthorizeQualification(PluginContext plugin, Entity savedLead, Guid? salesCallerId = null)
        {
            Guid repRoleId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesRepRoleId);
            Guid managerRoleId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesManagerRoleId);
            Guid administratorRoleId = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesAdministratorRoleId);

            CallerAuthorization.RequireSalesRecordScope(
                plugin, savedLead, repRoleId, managerRoleId, administratorRoleId, salesCallerId);

            CallerAuthorization.RequireRecordAccess(
                plugin,
                savedLead.ToEntityReference(),
                AccessRights.ReadAccess | AccessRights.WriteAccess |
                AccessRights.AppendAccess | AccessRights.AppendToAccess, salesCallerId);
        }
        private static void AuthorizeQualificationPrivileges(
            PluginContext plugin, QualificationData qualification, EntityReference owner)
        {
            CallerAuthorization.RequireTablePrivileges(
                plugin, CrmConstants.Tables.Lead,
                PrivilegeType.Read, PrivilegeType.Write,
                PrivilegeType.Append, PrivilegeType.AppendTo);

            CallerAuthorization.RequireTablePrivileges(
                plugin, CrmConstants.Tables.Opportunity,
                PrivilegeType.Create, PrivilegeType.Read,
                PrivilegeType.Write, PrivilegeType.Append,
                PrivilegeType.AppendTo);

            CallerAuthorization.RequireTablePrivileges(
                plugin, CrmConstants.Tables.Account,
                PrivilegeType.Read, PrivilegeType.AppendTo);

            CallerAuthorization.RequireTablePrivileges(
                plugin, CrmConstants.Tables.Contact,
                PrivilegeType.Read, PrivilegeType.AppendTo);

            if (!qualification.ExistingAccountId.HasValue)
            {
                CallerAuthorization.RequireTablePrivileges(
                    plugin, CrmConstants.Tables.Account,
                    PrivilegeType.Create, PrivilegeType.Write,
                    PrivilegeType.Append);
            }

            if (!qualification.ExistingContactId.HasValue)
            {
                CallerAuthorization.RequireTablePrivileges(
                    plugin, CrmConstants.Tables.Contact,
                    PrivilegeType.Create, PrivilegeType.Append);
            }

            if (owner.Id != plugin.Context.InitiatingUserId)
            {
                CallerAuthorization.RequireTablePrivileges(
                    plugin, CrmConstants.Tables.Opportunity,
                    PrivilegeType.Assign);

                if (!qualification.ExistingAccountId.HasValue)
                {
                    CallerAuthorization.RequireTablePrivileges(
                        plugin, CrmConstants.Tables.Account,
                        PrivilegeType.Assign);
                }

                if (!qualification.ExistingContactId.HasValue)
                {
                    CallerAuthorization.RequireTablePrivileges(
                        plugin, CrmConstants.Tables.Contact,
                        PrivilegeType.Assign);
                }
            }
        }
        internal static EntityReference ValidateLeadOwner(
            PluginContext plugin, IOrganizationService service, Entity savedLead)
        {
            EntityReference owner =
                savedLead.GetAttributeValue<EntityReference>(CrmConstants.Fields.OwnerId);

            if (owner == null || owner.LogicalName != CrmConstants.Tables.SystemUser)
            {
                throw CrmExeption.Create(
                    "CRM018",
                    "The Lead must have an eligible individual owner.",
                    plugin.Context.CorrelationId);
            }

            Entity ownerRecord = service.Retrieve(
                CrmConstants.Tables.SystemUser,
                owner.Id,
                new ColumnSet("isdisabled", "businessunitid"));

            EntityReference ownerBusinessUnit =
                ownerRecord.GetAttributeValue<EntityReference>("businessunitid");

            EntityReference leadBusinessUnit =
                savedLead.GetAttributeValue<EntityReference>(CrmConstants.Fields.OwningBusinessUnit);

            Guid salesA = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesABusinessUnitId);
            Guid salesB = CrmConfiguration.ReadRequiredGuid(plugin, CrmConfiguration.SalesBBusinessUnitId);
            Guid repRoleId = CrmConfiguration.ReadRequiredGuid(
            plugin, CrmConfiguration.SalesRepRoleId);

            Guid managerRoleId = CrmConfiguration.ReadRequiredGuid(
                plugin, CrmConfiguration.SalesManagerRoleId);
            Guid administratorRoleId = CrmConfiguration.ReadRequiredGuid(
                plugin, CrmConfiguration.SalesAdministratorRoleId);

            bool hasEligibleRole =
                CallerAuthorization.HasDirectRole(plugin, owner.Id, repRoleId, service) ||
                CallerAuthorization.HasDirectRole(plugin, owner.Id, managerRoleId, service) ||
                CallerAuthorization.HasDirectRole(plugin, owner.Id, administratorRoleId, service);
            if (!hasEligibleRole)
            {
                throw CrmExeption.Create(
                    "CRM018",
                    "The Lead owner does not have an eligible sales role.",
                    plugin.Context.CorrelationId);
            }
            
            if (!ownerRecord.Contains("isdisabled") ||
                ownerRecord.GetAttributeValue<bool>("isdisabled") ||
                ownerBusinessUnit == null || leadBusinessUnit == null ||
                ownerBusinessUnit.Id != leadBusinessUnit.Id ||
                (ownerBusinessUnit.Id != salesA && ownerBusinessUnit.Id != salesB))
            {
                throw CrmExeption.Create(
                    "CRM018",
                    "The Lead owner is outside the permitted sales ownership scope.",
                    plugin.Context.CorrelationId);
            }

            return owner;
        }
        internal static EntityReference RetrieveBaseCurrency(
            PluginContext plugin, IOrganizationService service)
        {
            Entity organization = service.Retrieve(
                CrmConstants.Tables.Organization,
                plugin.Context.OrganizationId,
                new ColumnSet(CrmConstants.Fields.BaseCurrencyId));

            EntityReference currency =
                organization.GetAttributeValue<EntityReference>(CrmConstants.Fields.BaseCurrencyId);

            if (currency == null || currency.LogicalName != CrmConstants.Tables.Currency || currency.Id == Guid.Empty)
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "The environment base currency is unavailable.",
                    plugin.Context.CorrelationId);
            }

            return currency;
        }
        internal static void ValidateLeadCurrency(
            PluginContext plugin, Entity savedLead, EntityReference baseCurrency)
        {
            EntityReference currency =
                savedLead.GetAttributeValue<EntityReference>(CrmConstants.Fields.TransactionCurrencyId);

            Money budget =
                savedLead.GetAttributeValue<Money>(CrmConstants.Fields.Budget);

            if ((currency != null && (currency.LogicalName != CrmConstants.Tables.Currency || currency.Id != baseCurrency.Id)) ||
                (budget != null && currency == null))
            {
                throw CrmExeption.Create(
                    "CRM008",
                    "Lead financial values must use the environment base currency.",
                    plugin.Context.CorrelationId);
            }
        }
        private static EntityReference ResolveAccount(
            PluginContext plugin, IOrganizationService service,
            QualificationData qualification, Entity savedLead,
            EntityReference owner, EntityReference baseCurrency)
        {
            if (qualification.ExistingAccountId.HasValue)
            {
                EntityReference accountReference = new EntityReference(
                    CrmConstants.Tables.Account,
                    qualification.ExistingAccountId.Value);

                CallerAuthorization.RequireRecordAccess(
                    plugin, accountReference,
                    AccessRights.ReadAccess | AccessRights.AppendToAccess);

                Entity account = service.Retrieve(
                    accountReference.LogicalName,
                    accountReference.Id,
                    new ColumnSet(CrmConstants.Fields.StateCode));

                RequireActiveCustomer(plugin, account);

                return accountReference;
            }

            Entity newAccount =
                QualificationData.BuildAccount(savedLead, owner, baseCurrency);

            newAccount.Id = qualification.GetCreatedRecordId(plugin.Context, CrmConstants.Tables.Account);
            Guid accountId = service.Create(newAccount);
            if (accountId != newAccount.Id)
                throw CrmExeption.Create("CRM006", "The created Account identity is inconsistent.", plugin.Context.CorrelationId);

            return new EntityReference(CrmConstants.Tables.Account, accountId);
        }

        private static EntityReference ResolveContact(
            PluginContext plugin, IOrganizationService service,
            QualificationData qualification, Entity savedLead,
            EntityReference account, EntityReference owner)
        {
            if (qualification.ExistingContactId.HasValue)
            {
                EntityReference contactReference = new EntityReference(
                    CrmConstants.Tables.Contact,
                    qualification.ExistingContactId.Value);

                CallerAuthorization.RequireRecordAccess(
                    plugin, contactReference,
                    AccessRights.ReadAccess | AccessRights.AppendToAccess);

                Entity contact = service.Retrieve(
                    contactReference.LogicalName,
                    contactReference.Id,
                    new ColumnSet(
                        CrmConstants.Fields.StateCode,
                        CrmConstants.Fields.NativeParentCustomer));

                RequireActiveCustomer(plugin, contact);

                EntityReference parentAccount =
                    contact.GetAttributeValue<EntityReference>(CrmConstants.Fields.NativeParentCustomer);

                if (parentAccount == null ||
                    parentAccount.LogicalName != CrmConstants.Tables.Account ||
                    parentAccount.Id != account.Id)
                {
                    throw CrmExeption.Create(
                        "CRM004",
                        "The selected Contact must belong to the selected Account.",
                        plugin.Context.CorrelationId);
                }

                return contactReference;
            }

            Entity newContact =
                QualificationData.BuildContact(savedLead, account, owner);

            newContact.Id = qualification.GetCreatedRecordId(plugin.Context, CrmConstants.Tables.Contact);
            Guid contactId = service.Create(newContact);
            if (contactId != newContact.Id)
                throw CrmExeption.Create("CRM006", "The created Contact identity is inconsistent.", plugin.Context.CorrelationId);

            return new EntityReference(CrmConstants.Tables.Contact, contactId);
        }

        internal static void RequireActiveCustomer(PluginContext plugin, Entity customer)
        {
            OptionSetValue state =
                customer.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode);

            if (state == null || state.Value != CrmConstants.RecordState.Active)
            {
                throw CrmExeption.Create(
                    "CRM003",
                    "The selected customer must be active.",
                    plugin.Context.CorrelationId);
            }
        }

        private static void SetNewAccountPrimaryContact(
            IOrganizationService service, EntityReference account, EntityReference contact)
        {
            Entity update = new Entity(account.LogicalName, account.Id)
            {
                [CrmConstants.Fields.NativePrimaryContact] = contact
            };

            service.Update(update);
        }

        private static bool IsAlreadyQualified(Entity lead)
        {
            return lead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StateCode)?.Value
                       == CrmConstants.RecordState.Inactive &&
                   lead.GetAttributeValue<OptionSetValue>(CrmConstants.Fields.StatusCode)?.Value
                       == CrmConstants.LeadStatus.Qualified;
        }

        private static void ReturnExistingQualification(PluginContext plugin, Entity lead, Guid? accountId, Guid? contactId)
        {
            EntityReference account =
                lead.GetAttributeValue<EntityReference>(CrmConstants.Fields.Account);

            EntityReference contact =
                lead.GetAttributeValue<EntityReference>(CrmConstants.Fields.Contact);

            EntityReference opportunity =
                lead.GetAttributeValue<EntityReference>(CrmConstants.Fields.Opportunity);

            if (account == null || contact == null || opportunity == null ||
                account.LogicalName != CrmConstants.Tables.Account ||
                contact.LogicalName != CrmConstants.Tables.Contact ||
                opportunity.LogicalName != CrmConstants.Tables.Opportunity)
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "The existing qualification result is unavailable.",
                    plugin.Context.CorrelationId);
            }

            CallerAuthorization.RequireRecordAccess(plugin, account, AccessRights.ReadAccess);
            CallerAuthorization.RequireRecordAccess(plugin, contact, AccessRights.ReadAccess);
            CallerAuthorization.RequireRecordAccess(plugin, opportunity, AccessRights.ReadAccess);

            IOrganizationService service =
                CallerAuthorization.GetInitiatingUserService(plugin);

            Entity savedOpportunity = service.Retrieve(
                opportunity.LogicalName,
                opportunity.Id,
                new ColumnSet(
                    CrmConstants.Fields.OriginatingLead,
                    CrmConstants.Fields.Account,
                    CrmConstants.Fields.PrimaryContact));

            EntityReference originatingLead =
                savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.OriginatingLead);

            EntityReference savedAccount =
                savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.Account);

            EntityReference savedContact =
                savedOpportunity.GetAttributeValue<EntityReference>(CrmConstants.Fields.PrimaryContact);

            if (originatingLead?.Id != lead.Id ||
                savedAccount?.Id != account.Id ||
                savedContact?.Id != contact.Id)
            {
                throw CrmExeption.Create(
                    "CRM005",
                    "The saved qualification result is inconsistent.",
                    plugin.Context.CorrelationId);
            }

            if ((accountId.HasValue && accountId.Value != account.Id) ||
                (contactId.HasValue && contactId.Value != contact.Id))
            {
                throw CrmExeption.Create(
                    "CRM003",
                    "The selected customer does not match the saved qualification.",
                    plugin.Context.CorrelationId);
            }

            SetResponse(
                plugin.Context, account.Id, contact.Id, opportunity.Id, true);
        }

        private static void SetResponse(
            IPluginExecutionContext context, Guid accountId,
            Guid contactId, Guid opportunityId, bool alreadyQualified)
        {
            context.OutputParameters[CrmConstants.Parameters.AccountId] = accountId;
            context.OutputParameters[CrmConstants.Parameters.ContactId] = contactId;
            context.OutputParameters[CrmConstants.Parameters.OpportunityId] = opportunityId;
            context.OutputParameters[CrmConstants.Parameters.WasAlreadyQualified] = alreadyQualified;
            context.OutputParameters[CrmConstants.Parameters.CorrelationId] =
                context.CorrelationId.ToString();
        }
    }
}