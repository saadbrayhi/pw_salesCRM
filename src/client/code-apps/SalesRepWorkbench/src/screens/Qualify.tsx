import { useEffect, useRef, useState } from 'react'
import type { User } from '../lib/session'
import { Vn_leadsstatuscode, Vn_leadsvn_source, Vn_leadsvn_rating } from '../generated/models/Vn_leadsModel'
import { calendar, failure, recordLink } from '../lib/today'
import { inspectLead, qualifyLead, verifySaved } from '../lib/qualificationData'
import {
  QualificationLinksError, assessLead, editDraft, emptyDraft, submissionGate, versionOf,
  type Choice, type FormValues, type Outcome, type QualificationResult, type Snapshot,
} from '../lib/qualify'
import RecordPicker from './RecordPicker'
import './Qualify.css'

type Props = {
  user: User
  leadId: string
  choose: (id: string) => void
  back: () => void
}

const paths = {
  reuse: 'Reuse an Account and one of its Contacts',
  contact: 'Reuse an Account and create a Contact',
  both: 'Create an Account and Contact from this Lead',
}

function Assessment({ row, org }: { row: Snapshot; org?: string }) {
  const url = recordLink(org, 'vn_lead', row.vn_leadid)
  const facts = {
    State: row.statecode === 0 ? 'Active' : row.statecode === 1 ? 'Inactive' : 'Unavailable',
    Status: row.statuscode == null ? '' : Vn_leadsstatuscode[row.statuscode],
    Company: row.vn_companyname,
    'Last name': row.vn_lastname,
    Email: row.vn_email,
    Phone: row.vn_phone,
    Source: Vn_leadsvn_source[row.vn_source],
    Rating: Vn_leadsvn_rating[row.vn_rating],
    'Next follow-up': calendar(row.vn_nextfollowupdate),
    'Business need': row.vn_need,
    'Next step': row.vn_nextstep,
    Budget: row.vn_budget,
    'Row version': versionOf(row),
  }
  return <section className="assessment" aria-label="Saved Lead">
    <p>Saved Lead</p>
    <h2>{row.vn_name || 'Untitled Lead'}</h2>
    {url && <a href={url} target="_blank" rel="noopener noreferrer">Open Lead in CRM (new tab)</a>}
    <dl>{Object.entries(facts).map(([label, value]) =>
      <div key={label}><dt>{label}</dt><dd>{value === 0 ? 0 : value || '—'}</dd></div>)}</dl>
  </section>
}

function Results({ result, org }: { result: QualificationResult; org?: string }) {
  const records = [
    ['Opportunity', 'vn_opportunity', result.ids.opportunity],
    ['Account', 'account', result.ids.account],
    ['Contact', 'contact', result.ids.contact],
  ]
  return <section className="result" role="status">
    <h2>{result.kind === 'created' ? 'Lead qualified' : 'Existing qualification found'}</h2>
    {result.kind === 'verified' && (
      <p>These are the verified saved links. This does not establish which request created them.</p>
    )}
    <dl>{records.map(([label, table, id]) => {
      const url = recordLink(org, table, id)
      return <div key={table}>
        <dt>{label}</dt>
        <dd>{url ? (
          <a href={url} target="_blank" rel="noopener noreferrer">
            {id}<span className="sr"> Open {label} in CRM in a new tab</span>
          </a>
        ) : id}</dd>
      </div>
    })}</dl>
    {!org && <p>CRM links are unavailable in this session.</p>}
    {result.correlation && <p>Correlation ID: {result.correlation}</p>}
  </section>
}

function Customer({ label, choice, clear }: { label: string; choice: Choice; clear: () => void }) {
  return <div className="selected">
    <div><b>{label}</b> · {choice.label}<small>{choice.id}</small></div>
    <button type="button" onClick={clear}>Change {label}</button>
  </div>
}

function Customers({ values, change }: { values: FormValues; change: (changes: Partial<FormValues>) => void }) {
  const { path, account, contact } = values

  function setAccount(choice?: Choice) {
    change({ account: choice?.id ?? '', accountLabel: choice?.label })
  }

  return <>
    <fieldset className="paths">
      <legend>Customer selection</legend>
      {(Object.keys(paths) as (keyof typeof paths)[]).map(key =>
        <label key={key}>
          <input type="radio" name="customer" checked={path === key} required onChange={() => change({ path: key })} />
          {paths[key]}
        </label>)}
    </fieldset>
    {path && path !== 'both' && (account
      ? <Customer label="Account" choice={{ id: account, label: values.accountLabel ?? '' }}
          clear={() => setAccount()} />
      : <RecordPicker kind="account" scope="" select={setAccount} />)}
    {path === 'reuse' && account && (contact
      ? <Customer label="Contact" choice={{ id: contact, label: values.contactLabel ?? '' }}
          clear={() => change({ contact: '', contactLabel: '' })} />
      : <RecordPicker key={account} kind="contact" scope={account}
          select={item => change({ contact: item.id, contactLabel: item.label })} />)}
    {path && <p>Reused customer records keep their current details and owners.</p>}
  </>
}

export default function Qualify({ user, leadId, choose, back }: Props) {
  const [row, setRow] = useState<Snapshot>()
  const [values, setValues] = useState<FormValues>(emptyDraft)
  const [result, setResult] = useState<Outcome>()
  const [error, setError] = useState('')
  const [readFailed, setReadFailed] = useState(false)
  const [busy, setBusy] = useState(false)
  const [revision, setRevision] = useState(0)
  const [pending, setPending] = useState(!!leadId)

  const gate = useRef(submissionGate())
  const heading = useRef<HTMLHeadingElement>(null)
  const feedback = useRef<HTMLDivElement>(null)

  useEffect(() => { heading.current?.focus() }, [])

  useEffect(() => {
    if (error || result) feedback.current?.focus()
  }, [error, result])

  useEffect(() => {
    if (!leadId) return

    let active = true

    async function load() {
      const saved = await inspectLead(leadId, user.id)
      if (!active) return

      setRow(saved)
      setReadFailed(false)
      setResult(undefined)

      if (saved.statuscode === 100000002) {
        const ids = await verifySaved(saved)
        if (active) setResult({ kind: 'verified', ids })
      } else {
        gate.current = submissionGate()
      }
    }

    load().catch(cause => {
      if (!active) return
      setReadFailed(true)
      const detail = cause instanceof Error && cause.message === 'Lead unavailable'
        ? 'Lead unavailable. Check ownership and access in CRM.'
        : cause instanceof QualificationLinksError
          ? 'Linked records are incomplete or inconsistent. Open the Lead in CRM for review.'
          : failure(cause)
      setError('Saved values could not be verified. ' + detail)
    }).finally(() => {
      if (active) setPending(false)
    })

    return () => { active = false }
  }, [leadId, user.id, revision])

  function clearConfirmation() {
    setValues(previous => ({ ...previous, confirmed: false }))
  }

  function refresh() {
    setPending(true)
    setError('')
    clearConfirmation()
    setRevision(previous => previous + 1)
  }

  function change(patch: Partial<FormValues>) {
    setValues(previous => editDraft(previous, patch))
    setError('')
    setResult(undefined)
  }

  const issues = row ? assessLead(row) : []
  const locked = result && result.kind !== 'rejected'
  const title = values.path === 'both' ? 'Account, Contact and Opportunity'
    : values.path === 'contact' ? 'Contact and Opportunity' : 'Opportunity'
  const ready = values.path === 'both' || (values.account && (values.path === 'contact' || values.contact))
  const qualified = row?.statuscode === 100000002
  const frozen = busy || pending || !!locked || issues.length > 0 || readFailed
  const showForm = row && !qualified && (!issues.length || values.path || values.name || values.date)
  const reviewedOpen = revision > 0 && row?.statecode === 0 && !pending && !error && !result

  async function readQualifiedAssessment(outcome: QualificationResult) {
    setReadFailed(false)
    setError('')

    try {
      const saved = await inspectLead(leadId, user.id)
      // Keep the current assessment until the saved records agree with the action.
      await verifySaved(saved, outcome.ids)
      setRow(saved)
    } catch {
      setReadFailed(true)
      setError(
        'Qualification result is available, but saved Lead ' +
        'details could not be verified. The assessment may be outdated.'
      )
    }
  }

  // Retry reading only. Never execute qualification again.
  async function retryReadback() {
    if (busy || !result || !('ids' in result)) return

    setBusy(true)

    try {
      await readQualifiedAssessment(result)
    } finally {
      setBusy(false)
    }
  }

  async function submit(event: React.FormEvent) {
    event.preventDefault()

    if (!row || frozen) return

    setBusy(true)
    setError('')

    try {
      const outcome = await gate.current(qualifyLead, row, values, new Date())

      if (outcome.kind === 'blocked') return

      setResult(outcome)
      clearConfirmation()

      if ('ids' in outcome) await readQualifiedAssessment(outcome)
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Review the qualification inputs.')
    } finally {
      setBusy(false)
    }
  }

  const today = new Date().toISOString().slice(0, 10)

  return <main className="qualify">
    <div className="heading">
      <div>
        <h1 tabIndex={-1} ref={heading}>Qualify</h1>
        <p>Convert a saved Contacted Lead into an Opportunity.</p>
      </div>
      <div className="actions">
        <button disabled={busy} onClick={back}>Back to Today</button>
        {leadId && <button disabled={busy} onClick={() => choose('')}>Choose another Lead</button>}
      </div>
    </div>

    {!leadId ? (
      <section>
        <h2>My open Leads</h2>
        <p>Choose a Lead to check its saved details, including follow-ups scheduled after today.</p>
        <RecordPicker kind="lead" scope={user.id} select={item => choose(item.id)} />
      </section>
    ) : (
      <>
        {pending && <p role="status">Checking saved Lead and qualification links…</p>}

        {(error || result) && (
          <div tabIndex={-1} ref={feedback} aria-label="Qualification feedback" role="group">
            {error && <div role="alert">{error}</div>}
            {result && 'message' in result && <div role="alert">{result.message}</div>}
          </div>
        )}

        {reviewedOpen && (
          <p role="status">
            Lead still open at readback. Review the current values and confirm again before submitting.
          </p>
        )}

        <div className="columns">
          {row && <Assessment row={row} org={user.orgUrl} />}

          {result && 'ids' in result ? (
            <div>
              <Results result={result} org={user.orgUrl} />
              {busy && <p role="status">Checking saved Lead details…</p>}
              {readFailed && (
                <button type="button" disabled={busy} onClick={retryReadback}>Retry readback</button>
              )}
            </div>
          ) : (
            <section>
              {qualified && <p role="status">Already qualified. Verify the linked records before using the result.</p>}

              {row && !qualified && issues.length > 0 && (
                <div className="issues">
                  <h2>Before qualification</h2>
                  <p>Update these requirements on the saved Lead, then refresh.</p>
                  <ul>{issues.map(issue => <li key={issue}>{issue}</li>)}</ul>
                </div>
              )}
              <button type="button" disabled={pending || busy} onClick={refresh}>
                {locked || qualified || readFailed ? 'Check saved result' : 'Refresh Lead'}
              </button>

              {showForm && (
                <form onSubmit={submit} aria-label="Opportunity and customer">
                  <fieldset disabled={frozen}>
                    <legend>Opportunity</legend>
                    <label>
                      Opportunity name
                      <input required maxLength={200} value={values.name}
                        onChange={e => change({ name: e.target.value })} />
                    </label>
                    <label>
                      Expected close date · UTC
                      <input type="date" required min={today} value={values.date}
                        onChange={e => change({ date: e.target.value })} />
                    </label>
                    <Customers values={values} change={change} />

                    {ready && (
                      <label className="confirmation">
                        <input type="checkbox" required checked={values.confirmed}
                          onChange={e => change({ confirmed: e.target.checked })} />
                        I confirm creation of the {title} for this Lead.
                      </label>
                    )}
                    <button className="primary" disabled={!ready || !values.confirmed}>Qualify Lead</button>
                  </fieldset>

                  {busy && <p role="status">Submitting qualification…</p>}
                </form>
              )}
            </section>
          )}
        </div>
      </>
    )}
  </main>
}
