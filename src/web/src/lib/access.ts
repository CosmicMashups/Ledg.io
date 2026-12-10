import type { components } from '@/api/schema'

export type Me = components['schemas']['Me']
export type Step = 'code' | 'setup' | 'ready'

export const canPost = (me: Me) => me.isAdmin || me.entities.some((e) => e.roles.includes('approver'))
export const rolesIn = (me: Me, entityId: string) => me.entities.find((e) => e.legalEntityId === entityId)?.roles ?? []

/** What is still needed after the password. The server enforces it; this only asks at the right moment. */
export function nextStep(me: Me, level: 'aal1' | 'aal2', hasAuthenticator: boolean): Step {
  if (level === 'aal2' || !canPost(me)) return 'ready'
  return hasAuthenticator ? 'code' : 'setup'
}

type Dated = { startDate: string; endDate: string; status: string }

export function openPeriod<P extends Dated>(periods: P[], today: string): P | undefined {
  const open = periods.filter((p) => p.status === 'open').sort((a, b) => a.startDate.localeCompare(b.startDate))
  return open.find((p) => p.startDate <= today && today <= p.endDate) ?? open.filter((p) => p.startDate <= today).at(-1) ?? open[0]
}
