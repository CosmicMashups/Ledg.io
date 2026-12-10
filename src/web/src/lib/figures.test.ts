import { describe, expect, it } from 'vitest'
import { daysLeft, groupJournals, performance, recentPeriods, sum } from './figures'

const row = (accountType: string, debit: number, credit: number) => ({ accountType, debit, credit })
const period = (id: string, startDate: string) => ({ id, startDate })
const journal = (status: string, accountingDate: string, amount = 1) => ({ status, accountingDate, amount })

describe('R-1 performance of one period', () => {
  it('takes revenue as credits and expenses as debits, and leaves other accounts out', () =>
    expect(performance([row('revenue', 0.1, 100.3), row('expense', 40.2, 0), row('asset', 500, 0)]))
      .toEqual({ revenue: 100.2, expense: 40.2, net: 60 }))
  it('is zero with nothing posted', () => expect(performance([])).toEqual({ revenue: 0, expense: 0, net: 0 }))
  it('goes negative on a loss', () => expect(performance([row('expense', 5, 0)]).net).toBe(-5))
})

it('R-2 amounts add without drifting', () => expect(sum([0.1, 0.2])).toBe(0.3))

describe('R-3 the periods the chart shows', () => {
  const all = ['2026-08-01', '2026-07-01', '2026-10-01', '2026-09-01'].map((d) => period(d, d))
  it('ends at the current one, oldest first', () =>
    expect(recentPeriods(all, '2026-09-01', 2).map((p) => p.id)).toEqual(['2026-08-01', '2026-09-01']))
  it('gives what there is when there are fewer', () => expect(recentPeriods(all, '2026-07-01', 6)).toHaveLength(1))
  it('gives nothing for an unknown period', () => expect(recentPeriods(all, 'x', 6)).toEqual([]))
})

describe('R-4 how journals are grouped', () => {
  const today = '2026-12-10'
  it('puts drafts apart, then the last 7 days, this month, and each earlier month, with totals', () => {
    const groups = groupJournals([
      journal('draft', '2026-10-01', 2), journal('posted', '2026-12-04'), journal('posted', '2026-12-03', 3),
      journal('posted', '2026-11-30'), journal('posted', '2026-11-02', 0.5),
    ], today)
    expect(groups.map((g) => [g.title, g.rows.length, g.total])).toEqual(
      [['Drafts', 1, 2], ['Last 7 days', 1, 1], ['Earlier in December', 1, 3], ['November 2026', 2, 1.5]])
  })
  it('does not call a future date part of the last 7 days', () =>
    expect(groupJournals([journal('posted', '2027-01-05')], today)[0].title).toBe('January 2027'))
  it('gives nothing for no journals', () => expect(groupJournals([], today)).toEqual([]))
})

it('R-5 days left in a period, never below zero', () => {
  expect(daysLeft('2026-12-31', '2026-12-10')).toBe(21)
  expect(daysLeft('2026-12-01', '2026-12-10')).toBe(0)
})
