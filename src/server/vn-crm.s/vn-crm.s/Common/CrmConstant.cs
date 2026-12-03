using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;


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
            public const string OpportunityBpf ="vn_opportunitysalesprocess";
            public const string Organization = "organization";
            public const string EnvironmentVariableDefinition ="environmentvariabledefinition";
            public const string EnvironmentVariableValue ="environmentvariablevalue";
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

        public static class EnvironmentVariables
        {
            public const string ApprovalAmount = "vn_ApprovalAmount";
            public const string ApprovalDiscount = "vn_ApprovalDiscount";
            public const string MaxDiscount = "vn_MaxDiscount";
            public const string StaleDays = "vn_StaleDays";
            public const string EscalationDays = "vn_EscalationDays";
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
    }
}
