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

function harness(execute, { savedOpportunity = {
  _vn_originatinglead_value: lead, _vn_account_value: account, _vn_primarycontact_value: contact,
}, lineAfter = [], } = {}) {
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
        const result = { opportunityName: "Example", customerPath: "bothNew", date: "2027-01-01" };
        storage.set(page.data, JSON.stringify({ ...data, result }));
      },
      async openConfirmDialog() { return { confirmed: true }; },
      async openAlertDialog(alert) { alerts.push(alert); },
    },
    WebApi: { online: {
      async retrieveRecord(table, id, query) {
        reads.push({ table, id, query });
        if (query === "?$select=statuscode" || query === "?$select=statuscode,vn_stage") return { "@odata.etag": 'W/"123"' };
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
      async execute(request) {
        requests.push(request);
        assert.equal(request.ExpectedRowVersion, 'W/"123"');
        return execute(request);
      },
    } },
  };

  const window = vm.createContext({
    window: {}, Xrm, crypto: { randomUUID }, sessionStorage: {
      getItem: (key) => storage.get(key) ?? null,
      setItem: (key, value) => storage.set(key, value),
      removeItem: (key) => storage.delete(key),
    },
  });
  vm.runInContext(script, window);

  function form(table, id) {
    return {
      getAttribute: () => null,
      data: { entity: { getId: () => id, getEntityName: () => table, getIsDirty: () => false,
        getPrimaryAttributeValue: () => "Example" }, refresh: async () => { refreshes++; } },
      ui: { refreshRibbon() {}, controls: [] },
    };
  }

  return {
    alerts, reads, requests,
    qualify: () => window.VN.Commands.qualify(form("vn_lead", lead)),
    remove: () => window.VN.Commands.removeLine(form("vn_opportunity", opportunity), [line]),
    refreshCount: () => refreshes,
  };
}

function interrupted() {
  throw new Error("Interrupted response");
}

test("Qualify preserves a definitive CRM rejection and correlation without recovery reads", async () => {
  const h = harness(() => { throw new Error("CRM021: Refresh the Lead.\nCorrelation ID: " + lead); });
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
  const h = harness(async () => ({ ok: true, json: async () => ({
    OpportunityId: opportunity, WasAlreadyQualified: false, CorrelationId: lead,
  }) }));
  await h.qualify();
  assert.equal(h.reads.length, 1);
  assert.equal(h.alerts[0].title, "Lead qualified");
});

test("Remove preserves returned HTTP errors even when the response body is unavailable", async () => {
  const h = harness(async () => ({ ok: false, status: 403, json: async () => { throw new Error("No JSON"); } }));
  await h.remove();
  assert.equal(h.reads.length, 2);
  assert.equal(h.refreshCount(), 0);
  assert.match(h.alerts[0].text, /Dataverse rejected/);
});

test("Remove preserves documented numeric Dataverse faults without attempting readback", async () => {
  const h = harness(() => { throw { errorCode: 0x80040333, message: "Definitive Dataverse fault" }; });
  await h.remove();
  assert.equal(h.reads.length, 2);
  assert.equal(h.refreshCount(), 0);
  assert.match(h.alerts[0].text, /Dataverse rejected/);
});

test("Remove reports an interrupted response with no visible Line as unconfirmed", async () => {
  const h = harness(interrupted);
  await h.remove();
  assert.equal(h.requests.length, 1);
  assert.equal(h.requests[0].LineId, line);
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
