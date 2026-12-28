import { useEffect, useState } from 'react'
import type { User } from '../lib/session'
import { fetchQueue, updateFollowUp, verifyFollowUp, type Activity, type Deal, type RecordRow } from '../lib/queues'
import {
  assess, boundaries, calendar, failure, instantOf, isReadbackFailure, recordLink,
  type Lead, type Queue,
} from '../lib/today'
import { Vn_leadsvn_rating } from '../generated/models/Vn_leadsModel'
import { Vn_opportunitiesvn_stage } from '../generated/models/Vn_opportunitiesModel'
import { Tasksprioritycode } from '../generated/models/TasksModel'

const queues = {
  leads: { name: 'Leads', title: 'Lead follow-ups', hint: 'Open leads due today or overdue, earliest first.' },
  tasks: { name: 'Tasks', title: 'Tasks',
    hint: 'Unfinished tasks due by the end of today, highest priority first for equal times.' },
  calls: { name: 'Phone calls', title: 'Phone calls', hint: 'Unfinished calls due by the end of today, earliest first.' },
  deals: { name: 'Opportunities', title: 'Open opportunities',
    hint: 'At risk or closing today through the next 7 UTC days, ordered by expected close.' },
}
const icons = {
  leads: 'M16 20v-2a4 4 0 0 0-4-4H7a4 4 0 0 0-4 4v2 M13 7a3.5 3.5 0 1 1-7 0 3.5 3.5 0 1 1 7 0 M19 8v6 M16 11h6',
  tasks: 'M9 5H5v16h14V5h-4 M9 3h6v4H9z M8 14l3 3 5-6',
  calls: 'M4 3h4l2 5-3 2q2 5 7 7l2-3 5 2v4C12 24 0 12 4 3Z',
  deals: 'M3 20h18 M5 16v-4 M11 16V9 M17 16v-6 M3 9l6-5 4 2 7-4',
  refresh: 'M20 11a8 8 0 1 0-2 7 M20 4v7h-7',
  open: 'M13 4h7v7 M20 4 10 14 M10 5H4v15h15v-6',
}

function Icon({ name }: { name: keyof typeof icons }) {
  return <svg aria-hidden="true" width="19" height="19" viewBox="0 0 24 24" fill="none"
    stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round"><path d={icons[name]} /></svg>
}

function utc(value?: string) {
  if (!value || !Number.isFinite(instantOf(value))) return 'Unavailable'
  return new Date(value).toISOString().slice(0, 16).replace('T', ' ') + ' UTC'
}

function RecordName({ org, table, id, title }: { org?: string; table: string; id: string; title: string }) {
  const href = recordLink(org, table, id)
  const label = title || 'Untitled record'
  return <h3>{href ? <a href={href} target="_blank" rel="noopener noreferrer">
    {label} <Icon name="open" /><span className="sr"> (opens in CRM in a new tab)</span>
  </a> : label}</h3>
}

function Due({ date, today }: { date?: string; today: string }) {
  const day = calendar(date)
  if (!day) return <span className="badge">Date unavailable</span>
  return day < today ? <span className="badge late">Overdue</span> : <span className="badge">Due today</span>
}

function ActivityRow({ row, org, today, call }: { row: Activity; org?: string; today: string; call: boolean }) {
  const due = instantOf(row.scheduledend)
  const dueDate = Number.isFinite(due) ? new Date(due).toISOString() : undefined
  return <article>
    <div className="record">
      <RecordName org={org} table={call ? 'phonecall' : 'task'} id={row.activityid} title={row.subject} />
      <span>{row.prioritycode == null ? 'Priority unavailable' : Tasksprioritycode[row.prioritycode] + ' priority'}</span>
    </div>
    <div className="due"><Due date={dueDate} today={today} />{utc(row.scheduledend)}</div>
  </article>
}

function DealRow({ row, org, now }: { row: Deal; org?: string; now: Date }) {
  const health = assess(row, now)
  if (!health) return null
  return <article className="deal">
    <div className="record">
      <RecordName org={org} table="vn_opportunity" id={row.vn_opportunityid} title={row.vn_name} />
      <span>{row.vn_stage == null ? 'Stage unavailable' : Vn_opportunitiesvn_stage[row.vn_stage]}</span>
    </div>
    <div className="health">
      {health.reasons.length > 0 && <strong className="badge late">At risk</strong>}
      {health.soon && <span className="badge">Closing soon</span>}
      {health.missing.length > 0 && <span className="badge warning">Data unavailable: {health.missing.join(', ')}</span>}
      {health.reasons.map(reason => <span key={reason}>{reason}</span>)}
    </div>
    <dl>
      <div><dt>Expected close</dt><dd>{calendar(row.vn_expectedclosedate) || 'Unavailable'}</dd></div>
      <div><dt>Last progress</dt><dd>{utc(row.vn_lastprogresson)}</dd></div>
      <div><dt>Next follow-up</dt><dd>{calendar(row.vn_nextfollowupdate) || 'Unavailable'}</dd></div>
    </dl>
  </article>
}

function LeadEditor({ lead, onSaved, onCancel }: {
  lead: Lead; onSaved: (row: Lead) => void; onCancel: () => void
}) {
  const [step, setStep] = useState(lead.vn_nextstep ?? '')
  const [date, setDate] = useState(calendar(lead.vn_nextfollowupdate))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>()
  const verify = isReadbackFailure(error)

  async function submit(event: React.FormEvent) {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    try {
      const saved = verify ? await verifyFollowUp(lead.vn_leadid) : await updateFollowUp(lead, { step, date })
      onSaved(saved)
    } catch (cause) {
      setError(cause ?? new Error())
    } finally {
      setBusy(false)
    }
  }

  return <form onSubmit={submit} aria-label={'Edit follow-up for ' + lead.vn_name}>
    <label>Next step
      <textarea rows={2} maxLength={500} value={step} disabled={busy || verify}
        onChange={event => setStep(event.target.value)} />
    </label>
    <label>Next follow-up date
      <input type="date" required value={date} disabled={busy || verify} onChange={event => setDate(event.target.value)} />
    </label>
    <div className="actions">
      <button className="primary" disabled={busy}>{busy ? 'Checking…' : verify ? 'Retry readback' : 'Save'}</button>
      <button type="button" disabled={busy} onClick={onCancel}>Cancel</button>
    </div>
    {error != null && <div role="alert">{failure(error)}</div>}
  </form>
}

function rowId(row: RecordRow) {
  if ('vn_leadid' in row) return row.vn_leadid
  if ('activityid' in row) return row.activityid
  return row.vn_opportunityid
}

function Worklist({ user, queue, now, editing, setEditing, onQualify }: {
  user: User; queue: Queue; now: Date; editing: string; setEditing: (id: string) => void; onQualify: (id: string) => void
}) {
  const [rows, setRows] = useState<RecordRow[]>([])
  const [next, setNext] = useState<string>()
  const [pending, setPending] = useState(true)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const today = boundaries(now).today

  // The component is keyed by queue and snapshot, so continuations never cross filters.
  useEffect(() => {
    let active = true
    fetchQueue(queue, user.id, now).then(page => {
      if (!active) return
      setRows(page.data)
      setNext(page.skipToken)
    }).catch(cause => {
      if (active) setError(failure(cause))
    }).finally(() => {
      if (active) setPending(false)
    })
    return () => { active = false }
  }, [queue, user.id, now])

  async function more() {
    if (pending) return
    setPending(true)
    setError('')
    try {
      const page = await fetchQueue(queue, user.id, now, next)
      setRows(previous => {
        const known = new Set(previous.map(rowId))
        return [...previous, ...page.data.filter(row => !known.has(rowId(row)))]
      })
      setNext(page.skipToken)
    } catch (cause) {
      setError(failure(cause))
    } finally {
      setPending(false)
    }
  }

  function saved(lead: Lead) {
    const date = calendar(lead.vn_nextfollowupdate)
    const due = lead.statecode === 0 && date && date <= today
    setRows(previous => {
      const others = previous.filter(row => rowId(row) !== lead.vn_leadid)
      if (!due) return others
      return [...others, lead].sort((a, b) => {
        if (!('vn_leadid' in a && 'vn_leadid' in b)) return 0
        return calendar(a.vn_nextfollowupdate).localeCompare(calendar(b.vn_nextfollowupdate)) || a.vn_rating - b.vn_rating
      })
    })
    setNotice('Saved · ' + lead.vn_name + ' — ' + (lead.vn_nextstep || 'No next step') +
      ' · Follow-up: ' + (date || 'Unavailable') + (due ? '' : ' · Removed from this queue'))
    setEditing('')
  }

  return <section aria-labelledby="queue">
    <header className="section-title"><h2 id="queue">{queues[queue].title}</h2>
      <p>{queues[queue].hint}</p>
    </header>
    {notice && <div role="status" className="notice">{notice}</div>}
    <div aria-busy={pending}>
      {rows.map(row => {
        if ('vn_opportunityid' in row) return <DealRow key={rowId(row)} org={user.orgUrl} row={row} now={now} />
        if ('activityid' in row) {
          return <ActivityRow key={rowId(row)} org={user.orgUrl} row={row}
            today={today} call={queue === 'calls'} />
        }
        return <article key={row.vn_leadid}>
          <div className="record">
            <RecordName org={user.orgUrl} table="vn_lead" title={row.vn_name} id={row.vn_leadid} />
            <span>{Vn_leadsvn_rating[row.vn_rating]} · {row.vn_nextstep || 'No next step recorded'}</span>
          </div>
          <div className="due">
            <Due date={row.vn_nextfollowupdate} today={today} />
            {calendar(row.vn_nextfollowupdate)}
          </div>
          {editing === row.vn_leadid ? (
            <LeadEditor lead={row} onCancel={() => setEditing('')} onSaved={saved} />
          ) : (
            <div className="actions">
              <button disabled={!!editing} aria-label={'Edit follow-up for ' + row.vn_name}
                onClick={() => { setNotice(''); setEditing(row.vn_leadid) }}>
                Edit follow-up
              </button>
              <button className="primary" disabled={!!editing} aria-label={'Qualify ' + row.vn_name}
                onClick={() => onQualify(row.vn_leadid)}>
                Qualify
              </button>
            </div>
          )}
        </article>
      })}
    </div>
    <footer>
      {pending && <p role="status">Loading {queues[queue].name.toLowerCase()}…</p>}
      {error && <div role="alert">{error}</div>}
      {!pending && !error && !rows.length && (
        <p role="status">{next ? 'No remaining items on this page.' : 'No authorized matching records.'}</p>
      )}
      {!pending && (next || error) && <button onClick={more}>{error ? 'Retry' : 'Load more'}</button>}
    </footer>
  </section>
}

export default function Today({ user, onQualify }: { user: User; onQualify: (id: string) => void }) {
  const [now, setNow] = useState(() => new Date())
  const [queue, setQueue] = useState<Queue>('leads')
  const [editing, setEditing] = useState('')

  return (
    <main>
      <div className="heading">
        <div><h1>Today</h1><p>My work as of {utc(now.toISOString())}</p></div>
        <div className="actions">
          <button className="primary" disabled={!!editing} onClick={() => onQualify('')}>Qualify a Lead</button>
          <button onClick={() => setNow(new Date())} disabled={!!editing}><Icon name="refresh" /> Refresh</button>
        </div>
      </div>
      {editing && <p role="status">Save or cancel your edit to refresh or switch queues.</p>}
      <div className="workspace">
        <nav aria-label="My queues">
          {(Object.keys(queues) as Queue[]).map(key =>
            <button key={key} aria-current={queue === key ? 'page' : undefined} disabled={!!editing}
              onClick={() => { setQueue(key); setNow(new Date()) }}>
              <Icon name={key} />{queues[key].name}
            </button>)}
        </nav>
        <Worklist key={queue + now.getTime()} user={user} queue={queue} now={now}
          editing={editing} setEditing={setEditing} onQualify={onQualify} />
      </div>
    </main>
  )
}
