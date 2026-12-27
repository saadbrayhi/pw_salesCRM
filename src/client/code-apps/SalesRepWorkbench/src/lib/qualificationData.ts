import { Vn_leadsService } from '../generated/services/Vn_leadsService'
import { Vn_opportunitiesService } from '../generated/services/Vn_opportunitiesService'
import { AccountsService } from '../generated/services/AccountsService'
import { ContactsService } from '../generated/services/ContactsService'
import { Vn_QualifyLeadService } from '../generated/services/Vn_QualifyLeadService'
import { checked, loadPage } from './today'
import { assessmentFilter, lookupQuery, readQualification, type Lookup, type Snapshot } from './qualify'

export async function search(kind: Lookup, scope: string, term: string, token?: string) {
  const options = lookupQuery(kind, scope, term)
  if (kind === 'lead') {
    const page = await loadPage(Vn_leadsService.getAll, options, token)
    return { token: page.skipToken, items: page.data.map(row => ({
      id: row.vn_leadid, label: [row.vn_name, row.vn_companyname].filter(Boolean).join(' · '),
    })) }
  }
  if (kind === 'account') {
    const page = await loadPage(AccountsService.getAll, options, token)
    return { token: page.skipToken, items: page.data.map(row => ({
      id: row.accountid, label: [row.name, row.accountnumber].filter(Boolean).join(' · '),
    })) }
  }
  const page = await loadPage(ContactsService.getAll, options, token)
  return { token: page.skipToken, items: page.data.map(row => ({
    id: row.contactid, label: [row.fullname, row.emailaddress1].filter(Boolean).join(' · '),
  })) }
}

// Both assessment and recovery read the saved row under the current Power Apps session.
export async function inspectLead(id: string, user: string) {
  // Include inactive rows here so a lost response can be resolved after qualification.
  const { data } = await loadPage<Snapshot>(Vn_leadsService.getAll, {
    filter: assessmentFilter(id, user),
    maxPageSize: 1,
    select: [
      'vn_leadid', 'statecode', 'statuscode', 'versionnumber', 'vn_name', 'vn_companyname',
      'vn_lastname', 'vn_source', 'vn_rating', 'vn_email', 'vn_phone', 'vn_need', 'vn_nextstep',
      'vn_nextfollowupdate', 'vn_budget', '_vn_account_value', '_vn_contact_value', '_vn_opportunity_value',
    ],
  })
  if (data.length !== 1 || data[0].vn_leadid.toLowerCase() !== id.toLowerCase()) throw new Error('Lead unavailable')
  return data[0]
}

export function verifySaved(row: Snapshot) {
  return readQualification(row, {
    account: async id => checked(await AccountsService.get(id, { select: ['accountid'] })),
    contact: async id => checked(await ContactsService.get(id, { select: ['contactid'] })),
    opportunity: async id => checked(await Vn_opportunitiesService.get(id, {
      select: ['vn_opportunityid', '_vn_originatinglead_value', '_vn_account_value', '_vn_primarycontact_value'],
    })),
  })
}

export const qualifyLead = Vn_QualifyLeadService.vn_QualifyLead
