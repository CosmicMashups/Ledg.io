import { describe, expect, it } from 'vitest'
import { canPost, nextStep, openPeriod, rolesIn } from './access'

const me = (isAdmin: boolean, ...roles: string[]) => ({ id: 'u', isAdmin, entities: [{ legalEntityId: 'e', roles }] })

describe('S2-2 who is asked for a code at sign-in', () => {
  it('administrators and approvers can post', () => {
    expect([me(true), me(false, 'approver'), me(false, 'preparer'), me(false, 'viewer')].map(canPost)).toEqual([true, true, false, false])
  })
  it('asks a posting user with an authenticator for its code', () => expect(nextStep(me(false, 'approver'), 'aal1', true)).toBe('code'))
  it('sets one up for a posting user without', () => expect(nextStep(me(true), 'aal1', false)).toBe('setup'))
  it('lets in a verified session', () => expect(nextStep(me(true), 'aal2', true)).toBe('ready'))
  it('never asks someone who cannot post', () => expect(nextStep(me(false, 'preparer'), 'aal1', true)).toBe('ready'))
  it('knows the roles in one company', () => {
    expect(rolesIn(me(false, 'viewer'), 'e')).toEqual(['viewer'])
    expect(rolesIn(me(false, 'viewer'), 'other')).toEqual([])
  })
})

describe('S2-3 the open period shown in the header', () => {
  const p = (startDate: string, endDate: string, status = 'open') => ({ startDate, endDate, status })
  const jan = p('2026-01-01', '2026-01-31'), feb = p('2026-02-01', '2026-02-28'), mar = p('2026-03-01', '2026-03-31')
  it('is the open period containing today', () => expect(openPeriod([jan, feb, mar], '2026-02-10')).toBe(feb))
  it('else the latest open one already begun', () => expect(openPeriod([jan, feb, mar], '2026-12-10')).toBe(mar))
  it('else the first open one ahead', () => expect(openPeriod([feb, mar], '2026-01-05')).toBe(feb))
  it('skips closed periods', () => expect(openPeriod([jan, p('2026-02-01', '2026-02-28', 'closed')], '2026-02-10')).toBe(jan))
  it('is none when nothing is open', () => expect(openPeriod([p('2026-01-01', '2026-01-31', 'closed')], '2026-01-05')).toBeUndefined())
})
