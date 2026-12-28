import test from 'node:test'
import assert from 'node:assert/strict'
import {
  editDraft, assessmentFilter, assessLead, versionOf, lookupQuery, requestArgs,
  submissionGate, savedResult, readQualification,
} from '../src/lib/qualify.ts'

const [id, account, contact, opp, other] = [1, 2, 3, 4, 5].map(n => n + '0000000-0000-4000-8000-000000000000')
const now = new Date('2028-02-29T23:59:59.999Z')
const lead = {
  vn_leadid: id, statecode: 0, statuscode: 100000001, vn_name: 'Pilot', vn_lastname: 'Test',
  vn_source: 100000000, vn_rating: 100000000, vn_phone: '+1 200', vn_nextfollowupdate: '2028-02-20',
  vn_companyname: 'Workshop', vn_need: 'Scheduling', vn_nextstep: 'Plan', '@odata.etag': 'W/"909"',
}
const input = { name: ' Pilot deal ', date: '2028-02-29', path: 'reuse', account, contact, confirmed: true }
const params = [id, 'Pilot deal', '2028-02-29T00:00:00Z', 'W/"909"']
const output = { AccountId: account, ContactId: contact, OpportunityId: opp, WasAlreadyQualified: false, CorrelationId: other }
const qualified = {
  ...lead, statecode: 1, statuscode: 100000002,
  _vn_account_value: account, _vn_contact_value: contact, _vn_opportunity_value: opp,
}
const saved = { vn_opportunityid: opp, _vn_originatinglead_value: id, _vn_account_value: account, _vn_primarycontact_value: contact }

test('readiness uses the saved Contacted Lead and lists every missing fact', () => {
  assert.deepEqual(assessLead(lead), [])
  const gaps = assessLead({ ...lead, statuscode: 100000000, vn_need: ' ', vn_companyname: null,
    vn_nextstep: '', vn_phone: '', vn_nextfollowupdate: null, vn_budget: -1 })
  assert.equal(gaps.length, 7)
  assert.throws(() => requestArgs(qualified, input, now))
})

test('prefer a lossless ETag and never submit unsafe numeric versions', () => {
  assert.equal(versionOf({ ...lead, versionnumber: 123 }), 'W/"909"')
  assert.equal(versionOf({ versionnumber: '9007199254740993' }), '9007199254740993')
  assert.equal(versionOf({ versionnumber: 123 }), '123')
  for (const value of [0, -1, 0.5, 9007199254740992, 'oops', undefined]) {
    assert.equal(versionOf({ versionnumber: value }), '')
  }
  assert.throws(() => requestArgs({ ...lead, '@odata.etag': undefined }, input, now))
})

test('reuse both uses generated Contact-before-Account order', () => {
  assert.deepEqual(requestArgs(lead, input, now), [...params, contact, account])
})
test('reuse Account omits Contact from the serialized request', () => {
  assert.deepEqual(requestArgs(lead, { ...input, path: 'contact', contact: '' }, now), [...params, undefined, account])
})
test('create both omits both lookup arguments', () => {
  assert.deepEqual(requestArgs(lead, { ...input, path: 'both', account: '', contact: '' }, now), params)
})
test('contact only, incomplete selection, hidden IDs, empty GUIDs and absent confirmation fail closed', () => {
  for (const patch of [{ path: '' }, { path: 'other' }, { account: '' }, { contact: '' }, { path: 'contact' },
    { path: 'both' }, { account: '00000000-0000-0000-0000-000000000000' }, { contact: 'bad' },
    { confirmed: false }, { path: 'contact', contact: '', confirmed: false },
    { path: 'both', account: '', contact: '', confirmed: false }]) {
    assert.throws(() => requestArgs(lead, { ...input, ...patch }, now))
  }
})

test('validate the name and calendar date again at the instant of submission', () => {
  for (const patch of [{ name: '  ' }, { name: 'x'.repeat(201) }, { date: '2028-02-30' }, { date: '2028-02-28' }]) {
    assert.throws(() => requestArgs(lead, { ...input, ...patch }, now))
  }
  assert.throws(() => requestArgs(lead, input, new Date('2028-03-01T00:00:00Z')))
})

test('queries scope open Leads to caller, escape searches and bind active Contacts to an Account', () => {
  assert.match(lookupQuery('lead', id, '').filter, new RegExp('_ownerid_value eq ' + id))
  assert.match(lookupQuery('account', '', "O'Neil").filter, /statecode eq 0 and contains\(name,'O''Neil'\)/)
  const contacts = lookupQuery('contact', account, 'Sam')
  assert.match(contacts.filter, new RegExp('statecode eq 0 and parentcustomerid_account/accountid eq ' + account))
  assert.equal(contacts.maxPageSize, 50)
  assert.equal(contacts.orderBy.at(-1), 'contactid asc')
  assert.throws(() => lookupQuery('contact', '', ''))
  assert.throws(() => lookupQuery('contact', account + ' or true', ''))
})

test('synchronous gate blocks double clicks and replay after a completed action', async () => {
  const submit = submissionGate()
  let calls = 0
  const invoke = async (...args) => {
    calls++
    assert.deepEqual(args, [...params, contact, account])
    return { success: true, data: output }
  }
  const first = submit(invoke, lead, input, now)
  assert.equal((await submit(invoke, lead, input, now)).kind, 'blocked')
  assert.equal((await first).kind, 'created')
  assert.equal((await submit(invoke, lead, input, now)).kind, 'blocked')
  assert.equal(calls, 1)
})

test('a definitive rejection preserves the input for explicit correction', async () => {
  const submit = submissionGate()
  const before = { ...input }
  const result = await submit(async () => ({ success: false, error: { message: 'CRM004: wrong parent' } }), lead, input, now)
  assert.equal(result.kind, 'rejected')
  assert.match(result.message, /CRM004/)
  assert.deepEqual(input, before)
  assert.equal((await submit(async () => ({ success: true, data: output }), lead, input, now)).kind, 'created')
})

test('stale versions and uncertain outcomes lock writes until a new assessment', async () => {
  for (const [invoke, kind] of [
    [async () => { throw new Error('CRM021: stale') }, 'stale'],
    [async () => ({ success: false, error: { status: 412 } }), 'stale'],
    [async () => { throw new Error('Lost response') }, 'uncertain'],
    [async () => ({ success: true, data: { OpportunityId: opp } }), 'uncertain'],
    [async () => ({ success: true, data: { ...output, ContactId: other } }), 'uncertain'],
  ]) {
    const submit = submissionGate()
    assert.equal((await submit(invoke, lead, input, now)).kind, kind)
    assert.equal((await submit(invoke, lead, input, now)).kind, 'blocked')
  }
})
test('already-qualified typed result remains distinct from creation', async () => {
  const result = await submissionGate()(async () => ({ success: true, data: { ...output, WasAlreadyQualified: true } }), lead, input, now)
  assert.equal(result.kind, 'existing')
  assert.equal(result.ids.opportunity, opp)
})
const readers = {
  account: async () => ({ accountid: account }),
  contact: async () => ({ contactid: contact }),
  opportunity: async () => saved,
}

test('post-qualification readback accepts matching action IDs regardless of casing', async () => {
  const leadId = 'abcdef00-0000-4000-8000-000000000000'
  const row = { ...qualified, _vn_account_value: leadId }
  const expected = { ...savedResult(row), account: leadId.toUpperCase() }
  const records = {
    ...readers,
    account: async () => ({ accountid: leadId }),
    opportunity: async () => ({ ...saved, _vn_account_value: leadId }),
  }
  assert.deepEqual(await readQualification(row, records, expected), savedResult(row))
})

test('consistent saved records must also match each of the three EXT10 output IDs', async () => {
  const expected = savedResult(qualified)
  for (const key of Object.keys(expected)) {
    await assert.rejects(readQualification(qualified, readers, { ...expected, [key]: other }), /do not match/)
  }
})

test('readback requires both Inactive state and Qualified status', async () => {
  const ids = savedResult(qualified)
  for (const patch of [{ statecode: 0 }, { statuscode: 100000003 }]) {
    await assert.rejects(readQualification({ ...qualified, ...patch }, readers, ids), /not qualified/)
  }
})

test('failed readback after success permits a read-only retry and keeps the action locked', async () => {
  for (const existing of [false, true]) {
    const submit = submissionGate()
    let writes = 0
    const invoke = async () => {
      writes++
      return { success: true, data: { ...output, WasAlreadyQualified: existing } }
    }
    const result = await submit(invoke, lead, input, now)
    const denied = { ...readers, opportunity: async () => { throw { status: 403 } } }
    await assert.rejects(readQualification(qualified, denied, result.ids))
    assert.deepEqual(result.ids, savedResult(qualified))
    assert.equal((await submit(invoke, lead, input, now)).kind, 'blocked')
    assert.deepEqual(await readQualification(qualified, readers, result.ids), result.ids)
    assert.equal(writes, 1)
  }
})

test('readback verifies each related record and reciprocal Opportunity links', async () => {
  assert.deepEqual(savedResult(qualified), { account, contact, opportunity: opp })
  assert.deepEqual(await readQualification(qualified, readers), savedResult(qualified))
  for (const key of Object.keys(saved).filter(k => k.startsWith('_'))) {
    await assert.rejects(readQualification(qualified, { ...readers, opportunity: async () => ({ ...saved, [key]: other }) }))
  }
  await assert.rejects(readQualification(qualified, { ...readers, contact: async () => { throw { status: 403 } } }))
  await assert.rejects(readQualification({ ...qualified, _vn_account_value: undefined }, readers))
  await assert.rejects(readQualification(lead, readers))
})

test('switching customer paths clears both selections; changing Account clears Contact and confirmation', () => {
  const chosen = { ...input, accountLabel: 'First', contactLabel: 'Selected' }
  const next = editDraft(chosen, { account: other, accountLabel: 'Second' })
  assert.equal(next.account, other)
  assert.equal(next.contact, '')
  assert.equal(next.contactLabel, '')
  assert.equal(next.confirmed, false)
  const both = editDraft(chosen, { path: 'both' })
  assert.equal(both.account, '')
  assert.equal(both.contact, '')
  assert.equal(both.accountLabel, '')
  assert.equal(both.confirmed, false)
  assert.equal(editDraft(chosen, { name: 'Revised' }).confirmed, false)
})

test('assessment filters on owner and exact Lead while retaining access to saved closed outcomes', () => {
  assert.equal(assessmentFilter(id, '{' + other + '}'), '_ownerid_value eq ' + other + ' and vn_leadid eq ' + id)
  assert.throws(() => assessmentFilter('bad', other))
  assert.throws(() => assessmentFilter(id, ''))
})

test('readback denial cannot unlock an uncertain submission or redispatch EXT10', async () => {
  const submit = submissionGate()
  let calls = 0
  const send = async () => { calls++; throw new Error('Timeout') }
  assert.equal((await submit(send, lead, input, now)).kind, 'uncertain')
  await assert.rejects(readQualification(qualified, {
    account: async () => { throw { status: 403 } },
    contact: async () => ({ contactid: contact }), opportunity: async () => saved,
  }))
  assert.equal((await submit(send, lead, input, now)).kind, 'blocked')
  assert.equal(calls, 1)
})

test('denied action redacts detail while keeping the rule and correlation', async () => {
  const rejected = await submissionGate()(async () => ({
    success: false, error: { message: 'CRM006: sensitive technical details. Correlation ID: ' + other },
  }), lead, input, now)
  assert.equal(rejected.kind, 'rejected')
  assert.match(rejected.message, /Access denied/)
  assert.ok(rejected.message.includes(other))
  assert.doesNotMatch(rejected.message, /sensitive/)
})

test('reassessment uses the new saved version and requires an explicit confirmation', async () => {
  const savedLead = { ...lead, '@odata.etag': 'W/"910"' }
  assert.throws(() => requestArgs(savedLead, { ...input, confirmed: false }, now))
  assert.equal(requestArgs(savedLead, input, now)[3], 'W/"910"')
})

test('generated EXT10 binds the Lead and serializes only the chosen optional IDs', async () => {
  // Run the actual generated method with an isolated local transport; never initialize the host.
  const { registerHooks } = await import('node:module')
  const hooks = registerHooks({
    resolve(specifier, context, resolve) {
      if (context.parentURL?.endsWith('/Vn_QualifyLeadService.ts')) {
        if (specifier === '@microsoft/power-apps/data') {
          return { shortCircuit: true, url: 'data:text/javascript,export function getClient(){return {executeAsync:async request=>request}}' }
        }
        if (specifier === '../../../.power/schemas/appschemas/dataSourcesInfo') {
          return { shortCircuit: true, url: 'data:text/javascript,export const dataSourcesInfo={}' }
        }
      }
      return resolve(specifier, context)
    },
  })
  try {
    const { Vn_QualifyLeadService } = await import('../src/generated/services/Vn_QualifyLeadService.ts')
    for (const [draft, lookups] of [
      [input, { ExistingAccountId: account, ExistingContactId: contact }],
      [{ ...input, path: 'contact', contact: '' }, { ExistingAccountId: account }],
      [{ ...input, path: 'both', account: '', contact: '' }, {}],
    ]) {
      const request = await Vn_QualifyLeadService.vn_QualifyLead(...requestArgs(lead, draft, now))
      const action = request.dataverseRequest.parameters
      assert.equal(action.operationName, 'vn_QualifyLead')
      assert.deepEqual(JSON.parse(JSON.stringify(action.body)), {
        id, OpportunityName: params[1], ExpectedCloseDate: params[2], ExpectedRowVersion: params[3], ...lookups,
      })
    }
  } finally {
    hooks.deregister()
  }
})

test('a partial saved conversion cannot be treated as a fresh Lead', () => {
  for (const field of ['_vn_opportunity_value', '_vn_contact_value', '_vn_account_value']) {
    assert.throws(() => requestArgs({ ...lead, [field]: other }, input, now))
  }
})

test('closed Lead and version conflicts require review even if the SDK omits punctuation', async () => {
  for (const message of ['CRM021', 'CRM005: Lead already closed']) {
    const submit = submissionGate()
    const invoke = async () => { throw new Error(message) }
    assert.equal((await submit(invoke, lead, input, now)).kind, 'stale')
    assert.equal((await submit(invoke, lead, input, now)).kind, 'blocked')
  }
})

test('a malformed or missing result never signals success', async () => {
  for (const data of [null, { ...output, WasAlreadyQualified: 'false' }, { ...output, AccountId: 'incorrect' },
    { ...output, CorrelationId: '' }, { ...output, OpportunityId: '00000000-0000-0000-0000-000000000000' }]) {
    const value = await submissionGate()(async () => ({ success: true, data }), lead, input, now)
    assert.equal(value.kind, 'uncertain')
  }
})
