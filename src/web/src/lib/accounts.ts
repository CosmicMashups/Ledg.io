type Node = { id: string; code: string; name: string; parentId?: string | null; accountType: string }
export const accountTypes = ['asset', 'liability', 'equity', 'revenue', 'expense'] as const
export const capital = (word: string) => word.charAt(0).toUpperCase() + word.slice(1)

/** Accounts by code, each parent followed by its own. */
export function tree<A extends Node>(accounts: A[]): (A & { depth: number })[] {
  const ids = new Set(accounts.map((a) => a.id))
  const sorted = [...accounts].sort((a, b) => a.code.localeCompare(b.code, undefined, { numeric: true }))
  const under = (parent: string | null, depth: number): (A & { depth: number })[] =>
    sorted.filter((a) => (a.parentId && ids.has(a.parentId) ? a.parentId : null) === parent)
      .flatMap((a) => [{ ...a, depth }, ...under(a.id, depth + 1)])
  return under(null, 0)
}

export function findAccounts<A extends { code: string; name: string }>(accounts: A[], text: string): A[] {
  const q = text.trim().toLowerCase()
  return accounts.filter((a) => a.code.toLowerCase().includes(q) || a.name.toLowerCase().includes(q))
}

export function parentChoices<A extends Node>(accounts: A[], type: string, self?: string) {
  const rows = tree(accounts)
  const barred = new Set<string>(self ? [self] : [])
  for (const r of rows) if (r.parentId && barred.has(r.parentId)) barred.add(r.id)   // tree order: parents come first
  return rows.filter((r) => r.accountType === type && !barred.has(r.id))
}

export function nextFiscalYearStart(periods: { endDate: string }[], today: string): string {
  const last = periods.map((p) => p.endDate).sort().at(-1)
  if (!last) return `${today.slice(0, 4)}-01-01`
  const day = new Date(`${last}T00:00:00Z`)
  day.setUTCDate(day.getUTCDate() + 1)
  return day.toISOString().slice(0, 10)
}
