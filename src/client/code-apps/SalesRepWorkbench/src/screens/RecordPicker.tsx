import { useEffect, useState } from 'react'
import { search } from '../lib/qualificationData'
import { failure } from '../lib/today'
import type { Choice, Lookup } from '../lib/qualify'

const names = { lead: 'Lead', account: 'Account', contact: 'Contact' }

export default function RecordPicker({ kind, scope, select }: {
  kind: Lookup; scope: string; select: (item: Choice) => void
}) {
  const [term, setTerm] = useState('')
  const [page, setPage] = useState({ query: '', token: '' })
  const [items, setItems] = useState<Choice[]>([])
  const [next, setNext] = useState<string>()
  const [error, setError] = useState('')
  const [pending, setPending] = useState(true)
  const name = names[kind]
  const queryChanged = term !== page.query

  useEffect(() => {
    let current = true
    search(kind, scope, page.query, page.token).then(result => {
      if (!current) return
      setItems(previous => page.token ? [...previous, ...result.items] : result.items)
      setNext(result.token)
    }).catch(cause => {
      if (current) setError(failure(cause))
    }).finally(() => {
      if (current) setPending(false)
    })
    return () => { current = false }
  }, [page, scope, kind])

  function load(query: string, token = '') {
    if (!token) setItems([])
    setPending(true)
    setError('')
    setNext(undefined)
    setPage({ query, token })
  }

  function searchOnEnter(event: React.KeyboardEvent<HTMLInputElement>) {
    if (event.key !== 'Enter') return
    event.preventDefault()
    load(term)
  }

  return <div className="picker">
    <div className="lookup">
      <label>Search {name} name
        <input type="search" value={term} maxLength={100} onChange={e => setTerm(e.target.value)}
          onKeyDown={searchOnEnter} />
      </label>
      <button type="button" onClick={() => load(term)}>Search</button>
    </div>
    {queryChanged && <p>Search to apply your new text.</p>}
    <ul aria-label={name + ' results'} aria-busy={pending}>
      {items.map(item => <li key={item.id}>
        <button type="button" onClick={() => select(item)} disabled={queryChanged}>
          <span>{item.label || 'Unnamed ' + name}<small>{item.id}</small></span>
          <span>Choose</span>
        </button>
      </li>)}
    </ul>
    {pending && <p role="status">Loading {name} records…</p>}
    {error && <div role="alert">{error}</div>}
    {!pending && !error && !items.length && (
      <p role="status">No accessible active {name} records match.</p>
    )}
    {error && <button type="button" onClick={() => load(page.query, page.token)}>Retry search</button>}
    {next && <button type="button" disabled={queryChanged} onClick={() => load(page.query, next)}>Load more</button>}
  </div>
}
