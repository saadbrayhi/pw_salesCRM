import { getContext } from '@microsoft/power-apps/app'

export type User = Awaited<ReturnType<typeof getCurrentUser>>

export async function getCurrentUser() {
  const context = await getContext()
  const userId = context.user.systemUserId

  if (!userId) {
    throw new Error('Dataverse user identity is unavailable.')
  }

  return {
    id: userId,
    fullName: context.user.fullName,
    orgUrl: context.app.dataverseOrgUrl,
  }
}
