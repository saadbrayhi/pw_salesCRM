import { Vn_leadsService } from '../generated/services/Vn_leadsService'
import { Vn_opportunitiesService } from '../generated/services/Vn_opportunitiesService'
import { AccountsService } from '../generated/services/AccountsService'
import { ContactsService } from '../generated/services/ContactsService'
import { Vn_QualifyLeadService } from '../generated/services/Vn_QualifyLeadService'
import { checked, loadPage } from './today'
import {
  assessmentFields, assessmentFilter, lookupQuery, readQualification, type Links, type Lookup, type Snapshot,
} from './qualify'

function choices<T>(
  page: { data: T[]; skipToken?: string },
  describe: (row: T) => [id: string, name: string | undefined, detail: string | undefined],
) {
  return {
    token: page.skipToken,
    items: page.data.map(row => {
      const [id, name, detail] = describe(row)
      return { id, label: [name, detail].filter(Boolean).join(' · ') }
    }),
  }
}

export async function search(kind: Lookup, scope: string, term: string, token?: string) {
  const options = lookupQuery(kind, scope, term)
  if (kind === 'lead') {
    const page = await loadPage(Vn_leadsService.getAll, options, token)
    return choices(page, row => [row.vn_leadid, row.vn_name, row.vn_companyname])
  }
  if (kind === 'account') {
    const page = await loadPage(AccountsService.getAll, options, token)
    return choices(page, row => [row.accountid, row.name, row.accountnumber])
  }
  const page = await loadPage(ContactsService.getAll, options, token)
  return choices(page, row => [row.contactid, row.fullname, row.emailaddress1])
}

export async function inspectLead(id: string, user: string) {
  // Include inactive rows here so a lost response can be resolved after qualification.
  const { data } = await loadPage<Snapshot>(Vn_leadsService.getAll, {
    filter: assessmentFilter(id, user),
    maxPageSize: 1,
    select: [...assessmentFields, 'versionnumber'],
  })
  if (data.length !== 1 || data[0].vn_leadid.toLowerCase() !== id.toLowerCase()) {
    throw new Error('Lead unavailable')
  }
  return data[0]
}

export function verifySaved(row: Snapshot, expected?: Links) {
  return readQualification(row, {
    account: async id => checked(await AccountsService.get(id, { select: ['accountid'] })),
    contact: async id => checked(await ContactsService.get(id, { select: ['contactid'] })),
    opportunity: async id => checked(await Vn_opportunitiesService.get(id, {
      select: ['vn_opportunityid', '_vn_originatinglead_value', '_vn_account_value', '_vn_primarycontact_value'],
    })),
  }, expected)
}

export const qualifyLead = Vn_QualifyLeadService.vn_QualifyLead
