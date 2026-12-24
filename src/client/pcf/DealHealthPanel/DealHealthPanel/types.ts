export interface DealHealthFacts {
    lastProgressOn: Date | null;
    expectedCloseDate: string | null;
    nextFollowupDate: string | null;
    stateCode: number | null;
}

export type DealHealthStatus =
    | "healthy"
    | "at-risk"
    | "closed"
    | "unavailable";
    
export type RiskReason =
    | "overdue-close"
    | "stale-progress"
    | "overdue-followup";

export type UnavailableFact =
    | keyof DealHealthFacts
    | "asOf";

export interface DealHealthResult {
    status: DealHealthStatus;
    reasons: RiskReason[];
    unavailableFacts: UnavailableFact[];
}
