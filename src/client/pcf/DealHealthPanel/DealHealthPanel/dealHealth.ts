import type {
    DealHealthFacts,
    DealHealthResult,
    RiskReason,
    UnavailableFact
} from "./types";

const STALE_PERIOD_MS = 14 * 24 * 60 * 60 * 1000;

function isValidDate(value: Date | null): value is Date {
    return value instanceof Date &&
        Number.isFinite(value.getTime());
}

function isValidDateOnly(value: string | null): value is string {
    if (!value || !/^\d{4}-\d{2}-\d{2}$/.test(value)) {
        return false;
    }

    const parsed = new Date(`${value}T00:00:00.000Z`);

    return isValidDate(parsed) &&
        parsed.toISOString().slice(0, 10) === value;
}

export function evaluateDealHealth(
    facts: DealHealthFacts,
    asOf: Date
): DealHealthResult {

    const reasons: RiskReason[] = [];
    const unavailableFacts: UnavailableFact[] = [];

    if (facts.stateCode === 1) {
        return {status: "closed",reasons,unavailableFacts};
    }

    // Risk assessment requires a known Open state
    if (facts.stateCode !== 0) {
        unavailableFacts.push("stateCode");

        return {
            status: "unavailable",
            reasons,
            unavailableFacts
        };
    }

    if (!isValidDate(asOf)) {
        unavailableFacts.push("asOf");

        return {
            status: "unavailable",
            reasons,
            unavailableFacts
        };
    }

    const utcToday = asOf.toISOString().slice(0, 10);

    if (!isValidDateOnly(facts.expectedCloseDate)) {
        unavailableFacts.push("expectedCloseDate");
    } else if (facts.expectedCloseDate < utcToday) {
        reasons.push("overdue-close");
    }

    if (!isValidDate(facts.lastProgressOn)) {
        unavailableFacts.push("lastProgressOn");
    } else if (
        asOf.getTime() - facts.lastProgressOn.getTime()
        > STALE_PERIOD_MS
    ) {
        reasons.push("stale-progress");
    }

    if (!isValidDateOnly(facts.nextFollowupDate)) {
        unavailableFacts.push("nextFollowupDate");
    } else if (facts.nextFollowupDate < utcToday) {
        reasons.push("overdue-followup");
    }

    return {
        status: unavailableFacts.length > 0
            ? "unavailable"
            : reasons.length > 0
                ? "at-risk"
                : "healthy",
        reasons,
        unavailableFacts
    };
}
