import type { IOperationResult } from '@microsoft/power-apps/data'
import type { IGetAllOptions } from '../generated/models/CommonModels'
import type { Vn_leads } from '../generated/models/Vn_leadsModel'
import type { Vn_opportunities } from '../generated/models/Vn_opportunitiesModel'
import type { Vn_leadsService } from '../generated/services/Vn_leadsService'

export type Queue = 'leads' | 'tasks' | 'calls' | 'deals'
const leadFields = [
  'vn_leadid', 'vn_name', 'vn_nextstep', 'vn_nextfollowupdate', 'vn_rating', 'statuscode', 'statecode'
] satisfies (keyof Vn_leads)[]
export type Lead = Pick<Vn_leads, typeof leadFields[number]>
type DealFacts = Pick<Vn_opportunities, 'statecode' | 'vn_expectedclosedate' | 'vn_lastprogresson' | 'vn_nextfollowupdate'>
const day = 86_400_000
const guid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i

export function validId(value: unknown): value is string {
  return typeof value === 'string' && guid.test(value) && value !== '00000000-0000-0000-0000-000000000000'
}

export function boundaries(now: Date) {
  const date = (offset: number) => new Date(now.getTime() + offset * day).toISOString().slice(0, 10)
  return {
    today: date(0), tomorrow: date(1), horizon: date(7),
    stale: new Date(now.getTime() - 14 * day).toISOString(),
  }
}

// Keep the calendar portion of Date Only fields without local timezone conversion.
const timestamp = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})$/

export function calendar(value?: string) {
  if (!value) return ''
  if (value.length > 10 && (!timestamp.test(value) || !Number.isFinite(Date.parse(value)))) return ''
  const date = value.slice(0, 10)
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) return ''
  const instant = Date.parse(date + 'T00:00:00Z')
  return Number.isFinite(instant) && new Date(instant).toISOString().startsWith(date) ? date : ''
}

export function instantOf(value?: string) {
  return value && value.length > 10 && calendar(value) ? Date.parse(value) : NaN
}

export function assess(deal: DealFacts, now: Date) {
  if (deal.statecode !== 0) return null
  const { today, stale, horizon } = boundaries(now)
  const close = calendar(deal.vn_expectedclosedate)
  const progress = instantOf(deal.vn_lastprogresson)
  const follow = calendar(deal.vn_nextfollowupdate)
  const reasons: string[] = []
  const missing: string[] = []
  if (!close) missing.push('Expected close')
  else if (close < today) reasons.push('Close overdue')
  if (!Number.isFinite(progress)) missing.push('Last progress')
  else if (progress < Date.parse(stale)) reasons.push('No progress for over 14 days')
  if (!follow) missing.push('Follow-up')
  else if (follow < today) reasons.push('Follow-up overdue')
  return { reasons, missing, soon: close >= today && close <= horizon }
}

export function queryFor(queue: Queue, user: string, now: Date): IGetAllOptions {
  const owner = user.replace(/^\{(.+)\}$/, '$1')
  if (!validId(owner)) {
    throw new Error('Dataverse user identity is unavailable.')
  }
  const { today, tomorrow, stale, horizon } = boundaries(now)
  const scope = '_ownerid_value eq ' + owner + ' and statecode eq 0 and '
  const maxPageSize = 50
  switch (queue) {
    case 'leads':
      return {
        maxPageSize, select: leadFields,
        filter: scope + 'vn_nextfollowupdate le ' + today,
        orderBy: ['vn_nextfollowupdate asc', 'vn_rating asc', 'vn_leadid asc'],
      }
    case 'tasks':
    case 'calls':
      return {
        maxPageSize, select: ['activityid', 'subject', 'scheduledend', 'prioritycode'],
        filter: scope + 'scheduledend lt ' + tomorrow + 'T00:00:00Z',
        orderBy: ['scheduledend asc', 'prioritycode desc', 'activityid asc'],
      }
    case 'deals':
      return {
        maxPageSize,
        select: ['vn_opportunityid', 'vn_name', 'statecode', 'vn_expectedclosedate',
          'vn_lastprogresson', 'vn_nextfollowupdate', 'vn_stage'],
        // Date Only columns use OData dates. Scheduled End and Last Progress use instants.
        // CA01 uses an inclusive seven-day UTC horizon. Overdue closes are also in this range.
        filter: scope + '(vn_expectedclosedate le ' + horizon + ' or vn_lastprogresson lt ' +
          stale + ' or vn_nextfollowupdate lt ' + today + ')',
        orderBy: ['vn_expectedclosedate asc', 'vn_nextfollowupdate asc', 'vn_opportunityid asc'],
      }
  }
}

export function checked<T>(result: IOperationResult<T>) {
  if (!result.success) throw result.error ?? new Error('Dataverse request failed')
  return result.data
}

export async function loadPage<T>(
  getAll: (options: IGetAllOptions) => Promise<IOperationResult<T[]>>,
  query: IGetAllOptions, skipToken?: string,
) {
  const result = await getAll(skipToken ? { ...query, skipToken } : query)
  const data = checked(result)
  if (!Array.isArray(data) || data.length > 50 || (skipToken && result.skipToken === skipToken)) {
    throw new Error('Invalid page response')
  }
  return { data, skipToken: result.skipToken }
}

export type Draft = { step: string; date: string }
class Validation extends Error {}
class Readback extends Error {}

type LeadService = Pick<typeof Vn_leadsService, 'update' | 'get'>

export async function readLead(service: LeadService, id: string) {
  try {
    const row = checked(await service.get<Lead>(id, { select: leadFields }))
    if (row?.vn_leadid !== id) throw new Error('Lead could not be verified')
    return row
  } catch (cause) {
    throw new Readback('Save accepted, but readback failed. ', { cause })
  }
}

export async function saveLead(service: LeadService, lead: Lead, draft: Draft) {
  if (lead.statecode !== 0) throw new Validation('Only open Leads can be edited.')
  if (!draft.date || calendar(draft.date) !== draft.date) throw new Validation('Enter a valid follow-up date.')
  const step = draft.step.trim()
  if (step.length > 500 || (lead.statuscode === 100000001 && !step)) {
    throw new Validation('Use up to 500 characters. Contacted Leads require a next step.')
  }

  const changes: Pick<Lead, 'vn_nextstep' | 'vn_nextfollowupdate'> = {}
  if (step !== (lead.vn_nextstep ?? '').trim()) changes.vn_nextstep = step
  if (draft.date !== calendar(lead.vn_nextfollowupdate)) changes.vn_nextfollowupdate = draft.date
  if (!Object.keys(changes).length) throw new Validation('Change the next step or follow-up date first.')
  checked(await service.update(lead.vn_leadid, changes))
  return readLead(service, lead.vn_leadid)
}

export function isReadbackFailure(error: unknown) {
  return error instanceof Readback
}

export function failure(error: unknown): string {
  if (error instanceof Readback) return error.message + failure(error.cause)
  if (error instanceof Validation) return 'Validation: ' + error.message
  const status = error && typeof error === 'object' && 'status' in error ? Number(error.status) : 0
  if (status === 401 || status === 403) return 'Access denied. Check your CRM permissions or session.'
  if (status === 400 || status === 422) return 'Validation failed. Check the values and CRM requirements.'
  if (status === 409 || status === 412) return 'The record changed. Check the current CRM values before retrying.'
  if (status === 404) return 'Record unavailable. Refresh the queue to check access.'
  return 'Temporary request failure. Check your connection and retry.'
}

export function recordLink(org: string | undefined, table: string, id: string) {
  if (!org || !guid.test(id)) return
  try {
    const url = new URL('/main.aspx', org)
    if (url.protocol !== 'https:') return
    url.search = new URLSearchParams({ appname: 'vn_VNSCRM', pagetype: 'entityrecord', etn: table, id }).toString()
    return url.href
  } catch {
    return undefined
  }
}
