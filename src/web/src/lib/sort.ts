// Sorting of a table by one column: ascending, descending, then the order the rows came in.
export type Sort = { column: number; direction: 'ascending' | 'descending' } | null
export type Key<T> = ((row: T) => string | number) | undefined

export const nextSort = (sort: Sort, column: number): Sort =>
  sort?.column !== column ? { column, direction: 'ascending' }
    : sort.direction === 'ascending' ? { column, direction: 'descending' } : null

const letters = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' })

export function sortRows<T>(rows: T[], sort: Sort, keys: Key<T>[]): T[] {
  const key = sort && keys[sort.column]
  if (!key) return rows
  const turn = sort.direction === 'ascending' ? 1 : -1
  return [...rows].sort((a, b) => {
    const x = key(a), y = key(b)
    if (x === '' || y === '') return Number(x === '') - Number(y === '')   // blanks last, both ways
    return turn * (typeof x === 'number' && typeof y === 'number' ? x - y : letters.compare(String(x), String(y)))
  })
}
