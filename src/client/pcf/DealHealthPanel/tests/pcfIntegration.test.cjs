const test = require("node:test");
const assert = require("node:assert/strict");

const { toDateOnly, readPanelInputs } =
    require("../DealHealthPanel/pcfInput.ts");

const { MinuteClock } =
    require("../DealHealthPanel/minuteClock.ts");


test("Date Only preserves the calendar date", () => {
    assert.equal(
        toDateOnly(new Date(2026, 11, 26)),
        "2026-12-26"
    );
});


test("Null and invalid dates remain unavailable", () => {
    assert.equal(toDateOnly(null), null);
    assert.equal(toDateOnly(new Date(NaN)), null);
});


test("Bound facts preserve the progress instant and stage", () => {

    const progress = new Date("2026-12-12T11:30:00Z");

    const panel = readPanelInputs({
        lastProgressOn: { raw: progress },
        expectedCloseDate: { raw: new Date(2026, 11, 26) },
        nextFollowupDate: { raw: new Date(2026, 11, 27) },
        stateCode: { raw: 0 },
        stage: { raw: 100000001 },
        nextStep: { raw: " Call customer " }
    });

    assert.equal(
        panel.facts.lastProgressOn.toISOString(),
        progress.toISOString()
    );

    assert.equal(
        panel.facts.expectedCloseDate,
        "2026-12-26"
    );

    assert.equal(
        panel.facts.nextFollowupDate,
        "2026-12-27"
    );

    assert.equal(panel.facts.stateCode, 0);
    assert.equal(panel.stage, "Develop");
    assert.equal(panel.nextStep, "Call customer");
});


test("Missing bound facts do not become healthy defaults", () => {

    const panel = readPanelInputs({});

    assert.deepEqual(panel.facts, {
        lastProgressOn: null,
        expectedCloseDate: null,
        nextFollowupDate: null,
        stateCode: null
    });

    assert.equal(panel.stage, "Not available");
    assert.equal(panel.nextStep, "Not available");
});


test("Clock starts once, ticks once per minute and stops", t => {

    t.mock.timers.enable({
        apis: ["setInterval"]
    });

    const clock = new MinuteClock();

    let ticks = 0;

    clock.subscribe(() => ticks++);

    clock.start();
    clock.start();

    t.mock.timers.tick(59_999);
    assert.equal(ticks, 0);

    t.mock.timers.tick(1);
    assert.equal(ticks, 1);

    t.mock.timers.tick(60_000);
    assert.equal(ticks, 2);

    clock.stop();

    t.mock.timers.tick(120_000);
    assert.equal(ticks, 2);
});


test("Unsubscribe removes the listener", t => {

    t.mock.timers.enable({
        apis: ["setInterval"]
    });

    const clock = new MinuteClock();

    let ticks = 0;

    const unsubscribe =
        clock.subscribe(() => ticks++);

    clock.start();
    unsubscribe();

    t.mock.timers.tick(60_000);

    assert.equal(ticks, 0);

    clock.stop();
});
test("Direct state binding preserves record state", () => {
    const cases = [
        [0, 0],
        [1, 1],
        [null, null],
        [undefined, null]
    ];

    for (const [raw, expected] of cases) {
        assert.equal(
            readPanelInputs({
                stateCode: { raw }
            }).facts.stateCode,
            expected
        );
    }
});