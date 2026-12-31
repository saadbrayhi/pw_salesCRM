namespace vn_crm.s.Common
{
    internal static class CrmConstants
    {
        public static class Tables
        {
            public const string Lead = "vn_lead";
            public const string Opportunity = "vn_opportunity";
            public const string Product = "vn_product";
            public const string OpportunityLine = "vn_opportunityline";
            public const string ApprovalRequest = "vn_approvalrequest";
            public const string Account = "account";
            public const string Contact = "contact";
            public const string Task = "task";
            public const string PhoneCall = "phonecall";
            public const string SystemUser = "systemuser";
            public const string BusinessUnit = "businessunit";
            public const string Currency = "transactioncurrency";
            public const string ActivityPointer = "activitypointer";
            public const string ActivityParty = "activityparty";
            public const string Team = "team";
            public const string OpportunityBpf = "vn_opportunitysalesprocess";
            public const string Organization = "organization";
            public const string EnvironmentVariableDefinition = "environmentvariabledefinition";
            public const string EnvironmentVariableValue = "environmentvariablevalue";
            public const string Workflow = "workflow";
            public const string ProcessStage = "processstage";
        }

        public static class CustomApis
        {
            public const string QualifyLead = "vn_QualifyLead";
            public const string TransitionOpportunity = "vn_TransitionOpportunity";
            public const string EditOpportunityLine = "vn_EditOpportunityLine";
            public const string ManageDealApproval = "vn_ManageDealApproval";
        }

        public static class RecordState
        {
            public const int Active = 0;
            public const int Inactive = 1;
        }

        public static class LeadStatus
        {
            public const int New = 100000000;
            public const int Contacted = 100000001;
            public const int Qualified = 100000002;
            public const int Disqualified = 100000003;
        }

        public static class OpportunityStatus
        {
            public const int Open = 100000000;
            public const int Won = 100000001;
            public const int Lost = 100000002;
        }

        public static class OpportunityStage
        {
            public const int Qualify = 100000000;
            public const int Develop = 100000001;
            public const int Propose = 100000002;
            public const int Close = 100000003;
        }

        public static class ApprovalResult
        {
            public const int Pending = 100000000;
            public const int Approved = 100000001;
            public const int Rejected = 100000002;
            public const int Superseded = 100000003;
            public const int Cancelled = 100000005;
        }

        public static class AccountType
        {
            public const int Prospect = 100000000;
            public const int Customer = 100000001;
            public const int Partner = 100000002;
        }

        public static class PreferredMethod
        {
            public const int Email = 100000000;
            public const int Phone = 100000001;
        }

        public static class LeadSource
        {
            public const int Website = 100000000;
            public const int Referral = 100000001;
            public const int ColdCall = 100000002;
            public const int Event = 100000003;
        }

        public static class LeadRating
        {
            public const int Hot = 100000000;
            public const int Warm = 100000001;
            public const int Cold = 100000002;
        }

        public static class LeadDisqualificationReason
        {
            public const int NoFit = 100000000;
            public const int NoBudget = 100000001;
            public const int NoResponse = 100000002;
            public const int Duplicate = 100000003;
        }

        public static class LossReason
        {
            public const int Price = 100000000;
            public const int Timing = 100000001;
            public const int Competitor = 100000002;
            public const int NoBudget = 100000003;
            public const int NoDecision = 100000004;
            public const int Other = 100000005;
        }

        public static class Fields
        {
            public const string Name = "vn_name";
            public const string Need = "vn_need";
            public const string DecisionMaker = "vn_decisionmaker";
            public const string ProposalSummary = "vn_proposalsummary";
            public const string ExpectedCloseDate = "vn_expectedclosedate";
            public const string Budget = "vn_budget";
            public const string BuyingTargetDate = "vn_buyingtargetdate";
            public const string NextStep = "vn_nextstep";
            public const string NextFollowUpDate = "vn_nextfollowupdate";
            public const string Account = "vn_account";
            public const string Contact = "vn_contact";
            public const string Opportunity = Tables.Opportunity;
            public const string QualifiedOn = "vn_qualifiedon";
            public const string TimeZoneRuleVersionNumber ="timezoneruleversionnumber";
            public const string DisqualifiedOn = "vn_disqualifiedon";
            public const string FirstName = "vn_firstname";
            public const string LastName = "vn_lastname";
            public const string CompanyName = "vn_companyname";
            public const string Email = "vn_email";
            public const string Phone = "vn_phone";
            public const string Source = "vn_source";
            public const string Rating = "vn_rating";
            public const string DisqualificationReason = "vn_disqualificationreason";
            public const string DisqualificationComments = "vn_disqualificationcomments";
            public const string DuplicateOf = "vn_duplicateof";
            public const string StateCode = "statecode";
            public const string StatusCode = "statuscode";
            public const string OwnerId = "ownerid";
            public const string OwningBusinessUnit = "owningbusinessunit";
            public const string TransactionCurrencyId = "transactioncurrencyid";
            public const string LeadId = "vn_leadid";
            public const string OpportunityId = "vn_opportunityid";
            public const string LastProgressOn = "vn_lastprogresson";
            public const string Stage = "vn_stage";
            public const string BaseCurrencyId = "basecurrencyid";
            public const string IsDisabled = "isdisabled";
            public const string BusinessUnitId = "businessunitid";
            public const string UniqueName = "uniquename";
            public const string StageName = "stagename";
            public const string Category = "category";
            public const string ActualCloseDate = "vn_actualclosedate";
            public const string ClosedAmount = "vn_closedamount";
            public const string CloseComments = "vn_closecomments";
            public const string LossReason = "vn_lossreason";
            public const string CreatedOn = "createdon";
            public const string Product = "vn_product";
            public const string Sku = "vn_sku";
            public const string UnitPrice = "vn_unitprice";
            public const string SnapshotName = "vn_snapshotname";
            public const string SnapshotSku = "vn_snapshotsku";
            public const string Quantity = "vn_quantity";
            public const string GrossAmount = "vn_grossamount";
            public const string DiscountAmount = "vn_discountamount";
            public const string NetAmount = "vn_netamount";
            public const string DiscountPercent = "vn_discountpercent";
            public const string OpportunityLineId = "vn_opportunitylineid";
            public const string ApprovalRequestId = "vn_approvalrequestid";
            public const string DealOwner = "vn_dealowner";
            public const string Approver = "vn_approver";
            public const string Responder = "vn_responder";
            public const string Result = "vn_result";
            public const string SubmittedOn = "vn_submittedon";
            public const string RespondedOn = "vn_respondedon";
            public const string SystemUserId = "systemuserid";

            public const string PrimaryContact = "vn_primarycontact";
            public const string OriginatingLead = "vn_originatinglead";
            public const string Probability = "vn_probability";
            public const string Total = "vn_total";
            public const string MaxDiscount = "vn_maxdiscount";
            public const string CommandSequence = "vn_commandsequence";
            public const string CurrentApproval = "vn_currentapproval";
            public const string StageEnteredOn = "vn_stageenteredon";

            public const string NativeName = "name";
            public const string NativeFirstName = "firstname";
            public const string NativeLastName = "lastname";
            public const string NativeEmail = "emailaddress1";
            public const string NativeMobilePhone = "mobilephone";
            public const string NativeParentCustomer = "parentcustomerid";
            public const string NativePrimaryContact = "primarycontactid";
            public const string AccountType = "vn_accounttype";
            public const string PreferredMethod = "vn_preferredmethod";
            public const string DoNotContact = "vn_donotcontact";

            public const string BpfOpportunity = "bpf_vn_opportunityid";
            public const string ActiveStageId = "activestageid";
            public const string TraversedPath = "traversedpath";
            public const string ProcessId = "processid";

            // EXT13 - Approval and identity fields
            public const string ResponseComments = "vn_responsecomments";
            public const string ParentSystemUserId = "parentsystemuserid";
            public const string ApplicationId = "applicationid";
            public const string EntraObjectId = "azureactivedirectoryobjectid";
        }

        public static class Messages
        {
            public const string Create = "Create";
            public const string Update = "Update";
            public const string Delete = "Delete";
            public const string Associate = "Associate";
            public const string Disassociate = "Disassociate";
            public const string SetState = "SetState";
            public const string SetStateDynamicEntity = "SetStateDynamicEntity";
        }

        public static class Parameters
        {
            public const string Target = "Target";
            public const string Relationship = "Relationship";
            public const string RelatedEntities = "RelatedEntities";

            public const string ExpectedRowVersion = "ExpectedRowVersion";
            public const string OpportunityName = "OpportunityName";
            public const string ExpectedCloseDate = "ExpectedCloseDate";
            public const string ExistingAccountId = "ExistingAccountId";
            public const string ExistingContactId = "ExistingContactId";
            public const string AccountId = "AccountId";
            public const string ContactId = "ContactId";
            public const string OpportunityId = "OpportunityId";
            public const string WasAlreadyQualified = "WasAlreadyQualified";
            public const string CorrelationId = "CorrelationId";

            public const string Command = "Command";
            public const string TargetStage = "TargetStage";
            public const string Comments = "Comments";
            public const string ActualCloseDate = "ActualCloseDate";
            public const string LossReasonParam = "LossReason";
            public const string Stage = "Stage";
            public const string StatusReason = "StatusReason";
            public const string CommandSequence = "CommandSequence";

            public const string Operation = "Operation";
            public const string LineId = "LineId";
            public const string ProductId = "ProductId";
            public const string Quantity = "Quantity";
            public const string DiscountPercent = "DiscountPercent";
            public const string Total = "Total";
            public const string WasAlreadyApplied = "WasAlreadyApplied";

            // EXT13 - Manage Deal Approval
            public const string RequestId = "RequestId";
            public const string ResponderEntraId = "ResponderEntraId";
            public const string Outcome = "Outcome";
            public const string Result = "Result";
            public const string Accepted = "Accepted";
            public const string Reason = "Reason";
        }

        public static class Pipeline
        {
            public const int PreOperation = 20;
            public const int MainOperation = 30;
            public const int Synchronous = 0;
        }
        public static class BusinessProcess
        {
            public const int Category = 4;
            public const int Activated = 1;
            public const string QualifyStageName = "Qualify";
        }
    }
}