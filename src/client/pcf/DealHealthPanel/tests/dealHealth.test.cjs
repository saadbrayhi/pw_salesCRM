const { test } = require("node:test");
const assert = require("node:assert/strict");

const {
    evaluateDealHealth
} = require("../DealHealthPanel/dealHealth.ts");

const asOf = new Date("2026-12-24T12:00:00Z");

const healthyFacts = {
    stateCode: 0,
    lastProgressOn: new Date("2026-12-20T12:00:00Z"),
    expectedCloseDate: "2026-12-30",
    nextFollowupDate: "2026-12-26"
};

const risks = [
    {
        reason: "overdue-close",
        changes: { expectedCloseDate: "2026-12-23" }
    },
    {
        reason: "stale-progress",
        changes: {
            lastProgressOn: new Date("2026-12-09T12:00:00Z")
        }
    },
    {
        reason: "overdue-followup",
        changes: { nextFollowupDate: "2026-12-23" }
    }
];

// Test every possible combination of the three risks.
for (let mask = 0; mask < 8; mask++) {
    const facts = { ...healthyFacts };
    const expectedReasons = [];

    risks.forEach((risk, index) => {
        if (mask & (1 << index)) {
            Object.assign(facts, risk.changes);
            expectedReasons.push(risk.reason);
        }
    });

    test(
        expectedReasons.join(" + ") || "Healthy opportunity",
        () => {
            const result = evaluateDealHealth(facts, asOf);

            assert.equal(
                result.status,
                expectedReasons.length ? "at-risk" : "healthy"
            );

            assert.deepEqual(result.reasons, expectedReasons);
            assert.deepEqual(result.unavailableFacts, []);
        }
    );
}

test("Exactly 14 days is not stale", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        lastProgressOn: new Date("2026-12-10T12:00:00Z")
    }, asOf);

    assert.equal(result.status, "healthy");
});

test("14 days and one millisecond is stale", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        lastProgressOn: new Date("2026-12-10T11:59:59.999Z")
    }, asOf);

    assert.deepEqual(result.reasons, ["stale-progress"]);
    assert.equal(result.status, "at-risk");
});

test("Dates due today are not overdue", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        expectedCloseDate: "2026-12-24",
        nextFollowupDate: "2026-12-24"
    }, asOf);

    assert.equal(result.status, "healthy");
});

test("Closed opportunity never displays active risks", () => {
    const result = evaluateDealHealth({
        stateCode: 1,
        lastProgressOn: null,
        expectedCloseDate: "2020-01-01",
        nextFollowupDate: "2020-01-01"
    }, asOf);

    assert.equal(result.status, "closed");
    assert.deepEqual(result.reasons, []);
});

for (const field of [
    "stateCode",
    "lastProgressOn",
    "expectedCloseDate",
    "nextFollowupDate"
]) {
    test(`Missing ${field} produces unavailable`, () => {
        const result = evaluateDealHealth({
            ...healthyFacts,
            [field]: null
        }, asOf);

        assert.equal(result.status, "unavailable");
        assert.ok(result.unavailableFacts.includes(field));
    });
}

test("Unknown state is unavailable", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        stateCode: 99
    }, asOf);

    assert.equal(result.status, "unavailable");
});

test("Invalid calendar date is unavailable", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        expectedCloseDate: "2026-02-30"
    }, asOf);

    assert.equal(result.status, "unavailable");
});

test("Invalid progress timestamp is unavailable", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        lastProgressOn: new Date("invalid")
    }, asOf);

    assert.equal(result.status, "unavailable");
});

test("Known risk is preserved when another fact is missing", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        lastProgressOn: null,
        expectedCloseDate: "2026-12-23"
    }, asOf);

    assert.equal(result.status, "unavailable");
    assert.deepEqual(result.reasons, ["overdue-close"]);
});

test("Calendar comparisons use UTC Today", () => {
    const result = evaluateDealHealth({
        ...healthyFacts,
        expectedCloseDate: "2026-12-24"
    }, new Date("2026-12-25T00:30:00+02:00"));

    assert.equal(result.status, "healthy");
});

test("Invalid evaluation clock is unavailable", () => {
    const result = evaluateDealHealth(
        healthyFacts,
        new Date("invalid")
    );

    assert.equal(result.status, "unavailable");
    assert.ok(result.unavailableFacts.includes("asOf"));
});
