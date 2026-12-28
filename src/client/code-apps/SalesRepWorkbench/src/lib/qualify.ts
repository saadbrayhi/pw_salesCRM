import type { IGetAllOptions } from '../generated/models/CommonModels'
import type { Vn_leads } from '../generated/models/Vn_leadsModel'
import type { Vn_QualifyLeadService } from '../generated/services/Vn_QualifyLeadService'
import type { Vn_opportunities } from '../generated/models/Vn_opportunitiesModel'
import { calendar, failure, validId } from './today.ts'

type Version = { '@odata.etag'?: unknown; versionnumber?: unknown }
export const assessmentFields = [
  'vn_leadid', 'statecode', 'statuscode', 'vn_name', 'vn_companyname',
  'vn_lastname', 'vn_source', 'vn_rating', 'vn_email', 'vn_phone', 'vn_need', 'vn_nextstep',
  'vn_nextfollowupdate', 'vn_budget', '_vn_account_value', '_vn_contact_value', '_vn_opportunity_value',
] satisfies (keyof Vn_leads)[]
export type Snapshot = Pick<Vn_leads, typeof assessmentFields[number]> & Version

export type Lookup = 'lead' | 'account' | 'contact'
export type Choice = { id: string; label: string }
type Draft = {
  name: string
  date: string
  path: '' | 'reuse' | 'contact' | 'both'
  account: string
  contact: string
  confirmed: boolean
}
export type FormValues = Draft & { accountLabel?: string; contactLabel?: string }

export function editDraft(previous: FormValues, patch: Partial<FormValues>): FormValues {
  const next = { ...previous, confirmed: false, ...patch }
  const pathChanged = previous.path !== next.path
  if (pathChanged) {
    next.account = ''
    next.accountLabel = ''
  }
  if (pathChanged || previous.account !== next.account) {
    next.contact = ''
    next.contactLabel = ''
  }
  return next
}

export const emptyDraft: Draft = { name: '', date: '', path: '', account: '', contact: '', confirmed: false }
type Action = typeof Vn_QualifyLeadService.vn_QualifyLead
export type Links = { account: string; contact: string; opportunity: string }
export type QualificationResult = { kind: 'created' | 'existing' | 'verified'; ids: Links; correlation?: string }
export type Outcome =
  | QualificationResult
  | { kind: 'rejected' | 'stale' | 'uncertain' | 'blocked'; message: string }

// The SDK model types versionnumber as number, but the Web API can return a 64-bit string.
export function versionOf(row: Version) {
  const tag = row['@odata.etag']
  if (typeof tag === 'string' && /^W\/"[1-9]\d*"$/.test(tag)) return tag
  const value = row.versionnumber
  if (typeof value === 'string' && /^[1-9]\d*$/.test(value)) return value
  return typeof value === 'number' && Number.isSafeInteger(value) && value > 0 ? String(value) : ''
}

export function assessLead(row: Snapshot) {
  const issues: string[] = []
  if (row.statecode !== 0 || row.statuscode !== 100000001) issues.push('Active / Contacted status')
  if (row._vn_account_value || row._vn_contact_value || row._vn_opportunity_value) {
    issues.push('Existing conversion links — verify this Lead in CRM before continuing')
  }
  if (!row.vn_name?.trim()) issues.push('Topic')
  if (!row.vn_companyname?.trim()) issues.push('Company name')
  if (!row.vn_lastname?.trim()) issues.push('Last name')
  if (row.vn_source == null) issues.push('Lead source')
  if (row.vn_rating == null) issues.push('Rating')
  if (!row.vn_phone?.trim() && !row.vn_email?.trim()) issues.push('Email or phone')
  if (row.vn_email?.trim() && !/^[^@\s]+@[^@\s]+$/.test(row.vn_email.trim())) issues.push('Valid email')
  if (row.vn_phone?.trim() && !/^\+?[0-9(). -]*\d[0-9(). -]*$/.test(row.vn_phone.trim())) issues.push('Valid phone')
  if (!row.vn_need?.trim()) issues.push('Business need')
  if (!row.vn_nextstep?.trim()) issues.push('Next step')
  if (!calendar(row.vn_nextfollowupdate)) issues.push('Next follow-up date')
  if (row.vn_budget != null && row.vn_budget < 0) issues.push('Nonnegative budget')
  if (!versionOf(row)) issues.push('Current Lead version — refresh before submitting')
  return issues
}

export function assessmentFilter(id: string, user: string) {
  const owner = user.replace(/^\{(.+)\}$/, '$1')
  if (!validId(id) || !validId(owner)) throw new Error('Invalid Lead or session.')
  return '_ownerid_value eq ' + owner + ' and vn_leadid eq ' + id
}

export function lookupQuery(kind: Lookup, scope: string, search: string): IGetAllOptions {
  if (kind === 'lead') scope = scope.replace(/^\{(.+)\}$/, '$1')
  const term = search.trim().replaceAll("'", "''")
  const name = { lead: 'vn_name', account: 'name', contact: 'fullname' }[kind]
  const id = { lead: 'vn_leadid', account: 'accountid', contact: 'contactid' }[kind]
  let filter = 'statecode eq 0'
  if (kind !== 'account') {
    if (!validId(scope)) throw new Error('Missing lookup scope.')
    filter += kind === 'lead' ? ' and _ownerid_value eq ' + scope
      : ' and parentcustomerid_account/accountid eq ' + scope
  }
  if (term) filter += ' and contains(' + name + ",'" + term + "')"
  return {
    filter, maxPageSize: 50, orderBy: [name + ' asc', id + ' asc'],
    select: [id, name, { lead: 'vn_companyname', account: 'accountnumber', contact: 'emailaddress1' }[kind]],
  }
}

export function requestArgs(row: Snapshot, draft: Draft, now: Date): Parameters<Action> {
  const issues = assessLead(row)
  if (issues.length || !validId(row.vn_leadid)) throw new Error('Review the saved Lead before qualification.')
  const { name, date, path, account, contact, confirmed } = draft
  if (!name.trim() || name.trim().length > 200) throw new Error('Enter an Opportunity name of up to 200 characters.')
  if (!date || date !== calendar(date) || date < now.toISOString().slice(0, 10)) {
    throw new Error('Expected close must be a valid date on or after UTC today.')
  }
  const required: [string, string, string, string] = [row.vn_leadid, name.trim(), date + 'T00:00:00Z', versionOf(row)]
  if (!confirmed) throw new Error('Confirm the records to create before qualifying.')
  // The generated method places Contact before Account. Undefined is omitted during JSON serialization.
  if (path === 'reuse' && validId(account) && validId(contact)) return [...required, contact, account]
  if (path === 'contact' && validId(account) && !contact) return [...required, undefined, account]
  if (path === 'both' && !account && !contact) return required
  throw new Error('Select the customers required by the chosen path.')
}

export class QualificationLinksError extends Error {}

function links(account: unknown, contact: unknown, opportunity: unknown) {
  if (!validId(account) || !validId(contact) || !validId(opportunity)) {
    throw new QualificationLinksError('Qualification links are incomplete. Check the saved Lead in CRM.')
  }
  return { account, contact, opportunity }
}

export function savedResult(row: Snapshot) {
  if (row.statecode !== 1 || row.statuscode !== 100000002) throw new QualificationLinksError('Lead is not qualified.')
  return links(row._vn_account_value, row._vn_contact_value, row._vn_opportunity_value)
}

type SavedDeal = Pick<Vn_opportunities,
  'vn_opportunityid' | '_vn_originatinglead_value' | '_vn_account_value' | '_vn_primarycontact_value'
>

export async function readQualification(row: Snapshot, read: {
  account: (id: string) => Promise<{ accountid: string }>
  contact: (id: string) => Promise<{ contactid: string }>
  opportunity: (id: string) => Promise<SavedDeal>
}, expected?: Links) {
  const ids = savedResult(row)
  const [account, contact, deal] = await Promise.all([
    read.account(ids.account), read.contact(ids.contact), read.opportunity(ids.opportunity),
  ])
  if (account.accountid !== ids.account || contact.contactid !== ids.contact ||
      deal.vn_opportunityid !== ids.opportunity || deal._vn_originatinglead_value !== row.vn_leadid ||
      deal._vn_account_value !== ids.account || deal._vn_primarycontact_value !== ids.contact) {
    throw new QualificationLinksError('Inconsistent qualification links.')
  }
  // After an action, a consistent saved conversion must also match the returned records.
  const keys = ['account', 'contact', 'opportunity'] as const
  if (expected && keys.some(key => ids[key].toLowerCase() !== expected[key].toLowerCase())) {
    throw new QualificationLinksError('Qualification links do not match the action result.')
  }
  return ids
}

function response(data: Record<string, unknown>, draft: Draft): Outcome {
  const ids = links(data.AccountId, data.ContactId, data.OpportunityId)
  const existing = data.WasAlreadyQualified
  if (typeof existing !== 'boolean' || !validId(data.CorrelationId) ||
      (draft.account && draft.account.toLowerCase() !== ids.account.toLowerCase()) ||
      (draft.contact && draft.contact.toLowerCase() !== ids.contact.toLowerCase())) {
    throw new Error('Unexpected qualification result.')
  }
  return { kind: existing ? 'existing' : 'created', ids, correlation: data.CorrelationId }
}

function rejection(cause: unknown): Outcome {
  const error = cause && typeof cause === 'object' ? cause : {}
  const status = 'status' in error ? Number(error.status) : 0
  const message = 'message' in error && typeof error.message === 'string' ? error.message : ''
  const code = message.match(/\bCRM\d{3}\b/)?.[0]
  const correlation = message.match(/Correlation ID:\s*([\da-f-]{36})/i)?.[1]
  const prefix = code ? code + ': ' : ''
  const reference = correlation ? ' Correlation ID: ' + correlation : ''
  if (code === 'CRM021' || code === 'CRM005' || status === 409 || status === 412) {
    const detail = 'The Lead changed or closed. Refresh and review the saved values before resubmitting.'
    return { kind: 'stale', message: prefix + detail + reference }
  }
  if (code || (status >= 400 && status < 500 && status !== 408)) {
    const reasons: Record<string, string> = {
      'CRM001': 'Review the required saved Lead fields.',
      'CRM002': 'Review the Contacted Lead, Opportunity name and UTC close date.',
      'CRM003': 'Check that the selected customers are active and accessible.',
      'CRM004': 'Choose a Contact belonging to the selected Account.',
      'CRM006': 'Access denied or protected operation. Verify your CRM permissions.',
      'CRM008': 'Check the Lead currency with your CRM administrator.',
      'CRM018': 'Check the Lead owner and authorized sales scope.',
    }
    const reason = code ? reasons[code] ?? 'Qualification rejected. Review the Lead and permissions.' : failure(error)
    return { kind: 'rejected', message: prefix + reason + reference }
  }
  return { kind: 'uncertain', message: 'Outcome unknown. Check the saved Lead before trying again.' + reference }
}

// One gate per saved assessment. Only a definite rejection can unlock this snapshot.
export function submissionGate() {
  let locked = false
  return async (invoke: Action, row: Snapshot, draft: Draft, now: Date): Promise<Outcome> => {
    if (locked) return { kind: 'blocked', message: 'This request is already being processed.' }
    const args = requestArgs(row, draft, now)
    locked = true
    try {
      const result = await invoke(...args)
      if (!result.success) throw result.error
      return response(result.data, draft)
    } catch (error) {
      const outcome = rejection(error)
      if (outcome.kind === 'rejected') locked = false
      return outcome
    }
  }
}
