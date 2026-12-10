import { describe, expect, it } from 'vitest'
import { findAccounts, nextFiscalYearStart, parentChoices, tree } from './accounts'

const a = (id: string, code: string, parentId: string | null = null, accountType = 'asset', name = id) => ({ id, code, name, parentId, accountType })
const list = [a('kid', '1010', 'top'), a('top', '1000'), a('grand', '1011', 'kid'), a('sale', '4000', null, 'revenue', 'Sales')]

describe('S3-3 accounts list under their parents', () => {
  it('orders by code, children after their parent, with depth', () => {
    expect(tree(list).map((r) => [r.id, r.depth])).toEqual([['top', 0], ['kid', 1], ['grand', 2], ['sale', 0]])
  })
  it('keeps an account whose parent is not in the list', () => {
    expect(tree([a('x', '9', 'gone')]).map((r) => r.id)).toEqual(['x'])
  })
  it('finds by code or name, any case', () => {
    expect(findAccounts(tree(list), 'sal').map((r) => r.id)).toEqual(['sale'])
    expect(findAccounts(tree(list), '101').map((r) => r.id)).toEqual(['kid', 'grand'])
    expect(findAccounts(tree(list), '  ')).toHaveLength(4)
  })
})

describe('S3-4 a parent is of the same type and is not the account or one under it', () => {
  it('offers only those', () => {
    expect(parentChoices(list, 'asset').map((r) => r.id)).toEqual(['top', 'kid', 'grand'])
    expect(parentChoices(list, 'asset', 'kid').map((r) => r.id)).toEqual(['top'])
    expect(parentChoices(list, 'revenue').map((r) => r.id)).toEqual(['sale'])
  })
})

describe('S3-5 the next fiscal year follows the last one', () => {
  it('starts the day after the latest end', () => {
    expect(nextFiscalYearStart([{ endDate: '2026-12-31' }, { endDate: '2025-12-31' }], '2026-12-10')).toBe('2027-01-01')
    expect(nextFiscalYearStart([{ endDate: '2027-06-30' }], '2026-12-10')).toBe('2027-07-01')
  })
  it('starts this January when there is none', () => {
    expect(nextFiscalYearStart([], '2026-12-10')).toBe('2026-01-01')
  })
})
