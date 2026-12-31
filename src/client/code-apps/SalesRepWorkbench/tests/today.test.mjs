import test from 'node:test'
import assert from 'node:assert/strict'
import { boundaries, assess, queryFor, loadPage, saveLead, failure, recordLink } from '../src/lib/today.ts'

const user = 'ab123456-7890-1234-5678-123456789abc'
const now = new Date('2028-02-29T23:30:00Z')
const deal = {
  statecode: 0, vn_expectedclosedate: '2028-03-07', vn_nextfollowupdate: '2028-02-29',
  vn_lastprogresson: '2028-02-15T23:30:00Z',
}

test('UTC boundaries include the entire leap day and the seventh closing day', () => {
  assert.deepEqual(boundaries(now), {
    today: '2028-02-29', tomorrow: '2028-03-01', horizon: '2028-03-07',
    stale: '2028-02-15T23:30:00.000Z',
  })
  assert.equal(boundaries(new Date('2027-01-01T00:30:00+02:00')).today, '2026-12-31')
  assert.deepEqual(assess(deal, now), { reasons: [], missing: [], soon: true })
  assert.equal(assess({ ...deal, vn_expectedclosedate: '2028-03-08' }, now).soon, false)
})

test('BR30 reports every overdue reason and uses a strict instant for progress', () => {
  const overdue = { ...deal, vn_expectedclosedate: '2028-02-28T00:00:00Z',
    vn_nextfollowupdate: '2028-02-27', vn_lastprogresson: '2028-02-15T23:29:59.999Z' }
  assert.deepEqual(assess(overdue, now).reasons, ['Close overdue', 'No progress for over 14 days', 'Follow-up overdue'])
  assert.equal(assess({ ...overdue, statecode: 1 }, now), null)
  assert.equal(assess({ ...deal, vn_lastprogresson: '2028-02-16T00:30:00+01:00' }, now).reasons.length, 0)
})

test('unavailable facts retain known risks', () => {
  const health = assess({ ...deal, vn_expectedclosedate: '2028-02-30', vn_lastprogresson: null, vn_nextfollowupdate: '2028-01-01' }, now)
  assert.deepEqual(health.missing, ['Expected close', 'Last progress'])
  assert.deepEqual(health.reasons, ['Follow-up overdue'])
})

test('only the session owner and open records, with stable per-table ordering and selected fields', () => {
  for (const queue of ['leads', 'tasks', 'calls', 'deals']) {
    const q = queryFor(queue, '{'+user+'}', now)
    assert.ok(q.filter.startsWith('_ownerid_value eq '+user+' and statecode eq 0 and '))
    assert.equal(q.maxPageSize, 50)
    assert.ok(q.select.includes(q.orderBy.at(-1).split(' ')[0]))
    assert.equal(q.top, undefined)
    if (queue === 'tasks' || queue === 'calls') {
      assert.match(q.filter, /scheduledend lt 2028-03-01T00:00:00Z/)
      assert.deepEqual(q.orderBy, ['scheduledend asc','prioritycode desc','activityid asc'])
    }
  }
  assert.throws(() => queryFor('leads', user+' or true', now))
  assert.match(queryFor('leads', user, now).filter, /vn_nextfollowupdate le 2028-02-29$/)
  const filter = queryFor('deals', user, now).filter
  assert.match(filter, /and \(vn_expectedclosedate le 2028-03-07 or vn_lastprogresson lt 2028-02-15T23:30:00.000Z or vn_nextfollowupdate lt 2028-02-29\)$/)
})

test('paging keeps the same query and opaque SDK token until exhausted', async () => {
  const query = queryFor('leads', user, now)
  const token = 'cookie%20/<>&+'
  const first = await loadPage(async options => {
    assert.deepEqual(options, query)
    return { success: true, data: [1], skipToken: token }
  }, query)
  const next = await loadPage(async options => {
    assert.deepEqual(options, { ...query, skipToken: token })
    return { success: true, data: [2] }
  }, query, first.skipToken)
  assert.deepEqual(next.data, [2])
  assert.equal(next.skipToken, undefined)
  await assert.rejects(loadPage(async () => ({ success: false, error: { status: 403 } }), query),
    error => failure(error).includes('Access denied'))
})

test('a repeated continuation or oversized response cannot silently become another page', async () => {
  const query = queryFor('calls', user, now)
  await assert.rejects(loadPage(async () => ({ success: true, data: [], skipToken: 'repeat' }), query, 'repeat'))
  await assert.rejects(loadPage(async () => ({ success: true, data: Array(51).fill(1) }), query))
})

test('error states distinguish access, invalid inputs and retryable failures without printing server data', () => {
  assert.match(failure({ status: 401 }), /Access denied/)
  assert.match(failure({ status: 400 }), /Validation/)
  assert.match(failure({ status: 503 }), /retry/)
  assert.doesNotMatch(failure({ status: 403, message: 'sensitive' }), /sensitive/)
})

const lead = { vn_leadid: user, vn_nextstep: 'Call', vn_nextfollowupdate: '2028-02-29', statecode: 0 }
const draft = { step: 'Book visit', date: '2028-03-01', ownerid: 'ignored' }
test('narrow Lead update reads back server values, even when update returns no body', async () => {
  const saved = { ...lead, vn_nextstep: 'Server value', vn_nextfollowupdate: draft.date }
  const result = await saveLead({
    update: async (id, patch) => {
      assert.equal(id, user)
      assert.deepEqual(patch, { vn_nextstep: draft.step, vn_nextfollowupdate: draft.date })
      return { success: true }
    },
    get: async (id, options) => {
      assert.equal(id, user)
      assert.ok(options.select.includes('vn_nextstep'))
      return { success: true, data: saved }
    },
  }, lead, draft)
  assert.deepEqual(result, saved)
})

test('validation prevents invalid changes and a rejected update retains the draft', async () => {
  let writes = 0
  const service = { update: async (_, patch) => {
    writes++
    assert.deepEqual(patch, { vn_nextstep: draft.step })
    return { success: false, error: { status: 400 } }
  }}
  for (const date of ['', '2028-02-30']) {
    await assert.rejects(saveLead(service, lead, { ...draft, date }), /date/)
  }
  assert.equal(writes, 0)
  await assert.rejects(saveLead(service, lead, { ...draft, date: lead.vn_nextfollowupdate }),
    error => failure(error).includes('Validation'))
  assert.equal(writes, 1)
  assert.equal(draft.step, 'Book visit')
})

test('a successful write followed by failed readback is unconfirmed', async () => {
  await assert.rejects(saveLead({ update: async () => ({ success: true }),
    get: async () => ({ success: false, error: { status: 403 } }) }, lead, draft),
    error => failure(error).includes('readback') && failure(error).includes('Access denied'))
})

test('closed and unchanged Leads cannot trigger writes; date-only edit sends a single column', async () => {
  const service = {
    update: async (_, patch) => {
      assert.deepEqual(patch, { vn_nextfollowupdate: draft.date })
      return { success: true }
    },
    get: async () => ({ success: true, data: { ...lead, vn_nextfollowupdate: draft.date } }),
  }
  const dateOnly = { ...draft, step: lead.vn_nextstep }
  await assert.rejects(saveLead(service, { ...lead, statecode: 1 }, dateOnly), /open Leads/)
  await assert.rejects(saveLead(service, lead, { ...dateOnly, date: lead.vn_nextfollowupdate }), /Change/)
  assert.equal((await saveLead(service, lead, dateOnly)).vn_nextfollowupdate, draft.date)
})

test('null facts have a distinct unavailable state and no closing-soon inference', () => {
  const missing = assess({ statecode: 0 }, now)
  assert.equal(missing.missing.length, 3)
  assert.equal(missing.soon, false)
  assert.deepEqual(missing.reasons, [])
})

test('malformed progress and date-only values cannot be healthy', () => {
  const invalid = assess({ ...deal, vn_lastprogresson: '2028-02-30T13:00:00Z', vn_nextfollowupdate: '2028-02-20invalid' }, now)
  assert.equal(invalid.missing.length, 2)
})

test('links use the host organization and exported CRM app', () => {
  const url = new URL(recordLink('https://example.crm.dynamics.com/', 'vn_lead', user))
  assert.equal(url.searchParams.get('appname'), 'vn_VNSCRM')
  assert.equal(url.searchParams.get('id'), user)
  assert.equal(recordLink('javascript:alert(1)', 'vn_lead', user), undefined)
})
