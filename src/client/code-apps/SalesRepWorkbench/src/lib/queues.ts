import { Vn_leadsService } from '../generated/services/Vn_leadsService'
import { TasksService } from '../generated/services/TasksService'
import { PhonecallsService } from '../generated/services/PhonecallsService'
import { Vn_opportunitiesService } from '../generated/services/Vn_opportunitiesService'
import type { Tasks } from '../generated/models/TasksModel'
import type { Phonecalls } from '../generated/models/PhonecallsModel'
import type { Vn_opportunities } from '../generated/models/Vn_opportunitiesModel'
import { loadPage, queryFor, readLead, saveLead, type Draft, type Lead, type Queue } from './today'

export type Activity = Pick<Tasks | Phonecalls, 'activityid' | 'subject' | 'scheduledend' | 'prioritycode'>
export type Deal = Pick<Vn_opportunities, 'vn_opportunityid' | 'vn_name' | 'statecode' | 'vn_expectedclosedate' |
  'vn_nextfollowupdate' | 'vn_lastprogresson' | 'vn_stage'>
export type RecordRow = Lead | Activity | Deal

export async function fetchQueue(queue: Queue, user: string, now: Date, token?: string) {
  const query = queryFor(queue, user, now)
  switch (queue) {
    case 'leads': return loadPage<Lead>(Vn_leadsService.getAll, query, token)
    case 'tasks': return loadPage<Activity>(TasksService.getAll, query, token)
    case 'calls': return loadPage<Activity>(PhonecallsService.getAll, query, token)
    case 'deals': return loadPage<Deal>(Vn_opportunitiesService.getAll, query, token)
  }
}

export const updateFollowUp = (lead: Lead, draft: Draft) => saveLead(Vn_leadsService, lead, draft)
export const verifyFollowUp = (id: string) => readLead(Vn_leadsService, id)
