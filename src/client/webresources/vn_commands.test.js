const assert = require("node:assert/strict");
const { randomUUID } = require("node:crypto");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const script = readFileSync(path.join(__dirname, "vn_commands.js"), "utf8");
const lead = "aaaaaaaa-aaaa-4aaa-aaaa-aaaaaaaaaaaa";
const opportunity = "bbbbbbbb-bbbb-4bbb-bbbb-bbbbbbbbbbbb";
const account = "cccccccc-cccc-4ccc-cccc-cccccccccccc";
const contact = "dddddddd-dddd-4ddd-dddd-dddddddddddd";
const line = "eeeeeeee-eeee-4eee-eeee-eeeeeeeeeeee";

const clientUrl = "https://example.crm.dynamics.com";
const qualificationResponse = {
  OpportunityId: opportunity, WasAlreadyQualified: false, CorrelationId: lead,
};

function harness(execute, {
  savedOpportunity = { _vn_originatinglead_value: lead, _vn_account_value: account, _vn_primarycontact_value: contact },
  lineAfter = [],
  customerPath = "bothNew",
  opportunitySnapshot = { "@odata.etag": 'W/"123"', vn_stage: 100000000 },
  visibleStage,
} = {}) {
  const alerts = [];
  const reads = [];
  const requests = [];
  const storage = new Map();
  let lineReads = 0;
  let refreshes = 0;
  const Xrm = {
    Navigation: {
      async navigateTo(page) {
        const data = JSON.parse(storage.get(page.data));
        assert.equal(page.webresourceName, "vn_vn_m3_command_input");
        const result = { opportunityName: "Example", customerPath, date: "2027-01-01" };
        storage.set(page.data, JSON.stringify({ ...data, result }));
      },
      async openConfirmDialog() { return { confirmed: true }; },
      async openAlertDialog(alert) { alerts.push(alert); },
    },
    Utility: {
      getGlobalContext: () => ({ getClientUrl: () => clientUrl }),
      async lookupObjects(options) {
        return options.defaultEntityType === "account" ? [{ id: account, name: "Account" }]
          : [{ id: contact, name: "Contact" }];
      },
    },
    WebApi: { online: {
      async retrieveRecord(table, id, query) {
        reads.push({ table, id, query });
        if (query === "?$select=statuscode") return { "@odata.etag": 'W/"123"' };
        if (query === "?$select=statuscode,vn_stage") return opportunitySnapshot;
        if (table === "vn_lead") return {
          statuscode: 100000002, _vn_opportunity_value: opportunity,
          _vn_account_value: account, _vn_contact_value: contact,
        };
        if (table === "vn_opportunity") return savedOpportunity;
        return { [table + "id"]: id };
      },
      async retrieveMultipleRecords(table, query) {
        reads.push({ table, query });
        assert.match(decodeURIComponent(query), new RegExp("vn_opportunitylineid eq " + line));
        assert.match(decodeURIComponent(query), new RegExp("_vn_opportunity_value eq " + opportunity));
        return { entities: ++lineReads === 1 ? [{ vn_snapshotname: "Example Line" }] : lineAfter };
      },
    } },
  };

  const window = vm.createContext({
    window: {}, Xrm, crypto: { randomUUID },
    async fetch(url, options) {
      const request = JSON.parse(options.body);
      requests.push({ url, options, request });
      return execute(request);
    },
    sessionStorage: {
      getItem: (key) => storage.get(key) ?? null,
      setItem: (key, value) => storage.set(key, value),
      removeItem: (key) => storage.delete(key),
    },
  });
  vm.runInContext(script, window);

  function form(table, id) {
    return {
      getAttribute: (column) => column === "vn_stage" && visibleStage !== undefined
        ? { getValue: () => visibleStage }
        : null,
      data: { entity: { getId: () => id, getEntityName: () => table, getIsDirty: () => false,
        getPrimaryAttributeValue: () => "Example" }, refresh: async () => { refreshes++; } },
      ui: { refreshRibbon() {}, controls: [] },
    };
  }

  return {
    alerts, reads, requests,
    qualify: () => window.VN.Commands.qualify(form("vn_lead", lead)),
    advance: () => window.VN.Commands.advance(form("vn_opportunity", opportunity)),
    remove: () => window.VN.Commands.removeLine(form("vn_opportunity", opportunity), [line]),
    refreshCount: () => refreshes,
  };
}

for (const [stage, next] of [[100000000, 100000001], [100000001, 100000002], [100000002, 100000003]]) {
  test("Advance sends the next stage and ETag from one persisted snapshot for " + stage, async () => {
    const version = 'W/"' + stage + '"';
    const h = harness(async () => ({ ok: true, json: async () => ({ CorrelationId: lead }) }), {
      opportunitySnapshot: { "@odata.etag": version, vn_stage: stage },
    });
    await h.advance();
    assert.deepEqual(h.reads, [{ table: "vn_opportunity", id: opportunity, query: "?$select=statuscode,vn_stage" }]);
    assert.equal(h.requests[0].url, clientUrl + "/api/data/v9.2/vn_opportunities(" + opportunity + ")/Microsoft.Dynamics.CRM.vn_TransitionOpportunity");
    assert.deepEqual(h.requests[0].request, { Command: "Advance", ExpectedRowVersion: version, TargetStage: next });
    assert.equal(h.refreshCount(), 1);
  });
}

test("Advance requires a current form, an available stage and ETag, and a forward destination", async () => {
  for (const [stage, version, visibleStage, message] of [
    [100000001, 'W/"123"', 100000000, /saved stage or status has changed/],
    [100000003, 'W/"123"', 100000003, /No further stage/],
    [0, 'W/"123"', undefined, /stage could not be read/],
    [undefined, 'W/"123"', undefined, /stage could not be read/],
    [100000000, undefined, undefined, /record version could not be read/],
  ]) {
    const h = harness(() => assert.fail("Advance must stop before invoking the Action"), {
      opportunitySnapshot: { "@odata.etag": version, vn_stage: stage },
      visibleStage,
    });
    await h.advance();
    assert.equal(h.requests.length, 0);
    assert.match(h.alerts[0].text, message);
  }
});

function interrupted() {
  throw new Error("Interrupted response");
}

test("Qualify preserves a definitive CRM rejection and correlation without recovery reads", async () => {
  const h = harness(async () => ({ ok: false, status: 400, json: async () => ({
    error: { message: "CRM021: Refresh the Lead.\nCorrelation ID: " + lead },
  }) }));
  await h.qualify();
  assert.equal(h.reads.length, 1);
  assert.equal(h.refreshCount(), 0);
  assert.match(h.alerts[0].text, new RegExp("CRM021.*\\nCorrelation ID: " + lead));
});

test("Qualify verifies reciprocal saved links on transport failure without confirming the attempt", async () => {
  const h = harness(interrupted);
  await h.qualify();
  assert.equal(h.requests.length, 1);
  assert.deepEqual(h.reads.slice(1).map(({ table }) => table), ["vn_lead", "vn_opportunity", "account", "contact"]);
  assert.equal(h.alerts[0].title, "Saved qualification found");
  assert.match(h.alerts[0].text, /outcome could not be confirmed/);
});

test("Qualify gives no success when reciprocal links disagree", async () => {
  const h = harness(interrupted, { savedOpportunity: { _vn_originatinglead_value: opportunity } });
  await h.qualify();
  assert.equal(h.refreshCount(), 0);
  assert.match(h.alerts[0].text, /could not confirm/);
});

test("Qualify keeps a confirmed Action response", async () => {
  const h = harness(async () => ({ ok: true, json: async () => qualificationResponse }));
  await h.qualify();
  assert.equal(h.reads.length, 1);
  assert.equal(h.alerts[0].title, "Lead qualified");
});

const customerPaths = [
  ["bothNew", {}],
  ["reuseAccount", { ExistingAccountId: account }],
  ["reuseBoth", { ExistingAccountId: account, ExistingContactId: contact }],
];

for (const [customerPath, selection] of customerPaths) {
  test("Qualify sends the correct Web API body for " + customerPath, async () => {
    const h = harness(async () => ({ ok: true, json: async () => qualificationResponse }), { customerPath });
    await h.qualify();
    assert.equal(h.requests.length, 1);
    const [{ url, options, request }] = h.requests;
    assert.equal(url, clientUrl + "/api/data/v9.2/vn_leads(" + lead + ")/Microsoft.Dynamics.CRM.vn_QualifyLead");
    assert.equal(options.method, "POST");
    assert.deepEqual(request, {
      ExpectedRowVersion: 'W/"123"',
      OpportunityName: "Example",
      ExpectedCloseDate: "2027-01-01T00:00:00Z",
      ...selection,
    });
  });
}

test("Remove preserves returned HTTP errors even when the response body is unavailable", async () => {
  const h = harness(async () => ({ ok: false, status: 403, json: async () => { throw new Error("No JSON"); } }));
  await h.remove();
  assert.equal(h.reads.length, 2);
  assert.equal(h.refreshCount(), 0);
  assert.match(h.alerts[0].text, /Dataverse rejected/);
});

test("Remove preserves documented numeric Dataverse faults without attempting readback", async () => {
  const h = harness(async () => ({ ok: false, status: 500, json: async () => ({
    error: { code: "0x80040333", message: "Definitive Dataverse fault" },
  }) }));
  await h.remove();
  assert.equal(h.reads.length, 2);
  assert.equal(h.refreshCount(), 0);
  assert.match(h.alerts[0].text, /Dataverse rejected/);
});

test("Remove reports an interrupted response with no visible Line as unconfirmed", async () => {
  const h = harness(interrupted);
  await h.remove();
  assert.equal(h.requests.length, 1);
  assert.deepEqual(h.requests[0].request, {
    Operation: "Remove", ExpectedRowVersion: 'W/"123"', LineId: line,
  });
  assert.equal(h.reads.length, 3);
  assert.equal(h.refreshCount(), 1);
  assert.equal(h.alerts[0].title, "Remove outcome unconfirmed");
  assert.match(h.alerts[0].text, /No matching Line is visible/);
});

test("Remove reports the still-visible Line without retrying automatically", async () => {
  const h = harness(interrupted, { lineAfter: [{ vn_opportunitylineid: line }] });
  await h.remove();
  assert.equal(h.requests.length, 1);
  assert.match(h.alerts[0].text, /still visible/);
});

test("Remove treats an incomplete success response as unconfirmed", async () => {
  const h = harness(async () => ({ ok: true, json: async () => ({}) }));
  await h.remove();
  assert.equal(h.requests.length, 1);
  assert.equal(h.alerts[0].title, "Remove outcome unconfirmed");
});

test("Remove refreshes normally after a confirmed Action response", async () => {
  const h = harness(async () => ({ ok: true, json: async () => ({ LineId: line, CorrelationId: lead }) }));
  await h.remove();
  assert.equal(h.reads.length, 2);
  assert.equal(h.refreshCount(), 1);
  assert.equal(h.alerts.length, 0);
});
