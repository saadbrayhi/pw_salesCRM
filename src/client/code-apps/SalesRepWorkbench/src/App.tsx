import { useEffect, useState } from 'react'
import { getCurrentUser } from './lib/session'
import Today from './screens/Today'
import Qualify from './screens/Qualify'

type User = Awaited<ReturnType<typeof getCurrentUser>>

export default function App() {
  const [lead, setLead] = useState<string | null>(null)
  const [user, setUser] = useState<User>()
  const [error, setError] = useState('')
  useEffect(() => {
    let active = true
    getCurrentUser().then(session => {
      if (active) setUser(session)
    }).catch(() => {
      if (active) setError('Unable to verify your Dataverse session. Reopen the workbench in Power Apps.')
    })
    return () => { active = false }
  }, [])

  if (error) return <main role="alert">{error}</main>
  if (!user) return <main role="status">Loading your Power Apps session…</main>

  return <>
    <header className="brand">
      <span className="mark" aria-hidden="true"><i /><i /><i /></span>
      Sales Rep Workbench <span className="user">{user.fullName}</span>
    </header>
    {lead === null
      ? <Today user={user} onQualify={setLead} />
      : <Qualify key={lead} user={user} leadId={lead} choose={setLead} back={() => setLead(null)} />}
  </>
}
