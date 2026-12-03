
using System;
using vn_crm.s.Common;

namespace vn_crm.s.Domain
{  
    internal static class ApprovalRules
    {
        //  Determine whether approval is required
        public static bool RequiresApproval(decimal total,decimal maxDiscount,decimal approvalAmount,decimal approvalDiscount)
        {
            return total >= approvalAmount ||
                   maxDiscount > approvalDiscount;
        }

        //  Determine whether the Request
        // must become Superseded after a real Line change
        public static bool ShouldSupersede(int currentResult)
        {
            return currentResult ==
                       CrmConstants.ApprovalResult.Pending ||
                   currentResult ==
                       CrmConstants.ApprovalResult.Approved;
        }
        //  Validate the commercial snapshot
        public static bool IsApprovedSnapshotValid(
            int result,
            Guid opportunityId,
            Guid requestOpportunityId,
            Guid currentRequestId,
            Guid requestId,
            Guid currentOwnerId,
            Guid snapshotOwnerId,
            decimal currentTotal,
            decimal snapshotTotal,
            decimal currentMaxDiscount,
            decimal snapshotMaxDiscount)
        {
            return result ==
                   CrmConstants.ApprovalResult.Approved &&
                   currentRequestId != Guid.Empty &&
                   currentRequestId == requestId &&
                   opportunityId == requestOpportunityId &&
                   currentOwnerId == snapshotOwnerId &&
                   currentTotal == snapshotTotal &&
                   currentMaxDiscount == snapshotMaxDiscount;
        }
    }
}
