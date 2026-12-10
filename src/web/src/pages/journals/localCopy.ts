import type { Line } from '@/lib/journal'

export type Entry = { date: string; description: string; lines: Line[] }
export type Copy = { at: number; version: number; entry: Entry }

const week = 7 * 24 * 60 * 60 * 1000
export const copyKey = (user: string, company: string, journal: string) => `ledg.draft.${user}.${company}.${journal}`

export function readCopy(key: string): Copy | undefined {
  try {
    const copy = JSON.parse(localStorage.getItem(key) ?? 'null') as Copy | null
    if (copy && Date.now() - copy.at < week) return copy
  } catch { /* unreadable: treat as none */ }
  localStorage.removeItem(key)
}

export const writeCopy = (key: string, version: number, entry: Entry) =>
  localStorage.setItem(key, JSON.stringify({ at: Date.now(), version, entry } satisfies Copy))
export const dropCopy = (key: string) => localStorage.removeItem(key)

/** Two entries say the same thing, whatever their line keys. */
export const same = (a: Entry, b: Entry) => {
  const plain = (e: Entry) => JSON.stringify([e.date, e.description, e.lines.filter((l) => l.accountId || l.debit || l.credit).map((l) => ({ ...l, key: '' }))])
  return plain(a) === plain(b)
}
