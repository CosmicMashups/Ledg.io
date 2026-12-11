import { describe, expect, it } from 'vitest'
import { nextSort, sortRows } from './sort'

const rows = [{ n: 'b10', a: '5' }, { n: 'B2', a: '-3' }, { n: '', a: '40' }, { n: 'a', a: '5' }]
const keys = [(r: (typeof rows)[number]) => r.n, (r: (typeof rows)[number]) => Number(r.a)]
const names = (list: typeof rows) => list.map((r) => r.n)

describe('table sorting', () => {
  it('goes ascending, descending, then back to normal, and starts again on another column', () => {
    const up = nextSort(null, 0)
    expect(up).toEqual({ column: 0, direction: 'ascending' })
    const down = nextSort(up, 0)
    expect(down).toEqual({ column: 0, direction: 'descending' })
    expect(nextSort(down, 0)).toBeNull()
    expect(nextSort(down, 1)).toEqual({ column: 1, direction: 'ascending' })
  })
  it('leaves the order alone when normal', () => {
    expect(sortRows(rows, null, keys)).toBe(rows)
  })
  it('orders text by letters and the numbers inside it, with blanks last both ways', () => {
    expect(names(sortRows(rows, { column: 0, direction: 'ascending' }, keys))).toEqual(['a', 'B2', 'b10', ''])
    expect(names(sortRows(rows, { column: 0, direction: 'descending' }, keys))).toEqual(['b10', 'B2', 'a', ''])
  })
  it('orders amounts by value, keeps ties in their order and does not change the input', () => {
    expect(names(sortRows(rows, { column: 1, direction: 'ascending' }, keys))).toEqual(['B2', 'b10', 'a', ''])
    expect(names(sortRows(rows, { column: 1, direction: 'descending' }, keys))).toEqual(['', 'b10', 'a', 'B2'])
    expect(names(rows)).toEqual(['b10', 'B2', '', 'a'])
  })
})
