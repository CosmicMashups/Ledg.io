// Figures worked out on the screen from what the server already gives.

/** Adds amounts as whole ten-thousandths, so cents do not drift. */
export const sum = (amounts: (number | string)[]) => amounts.reduce<number>((t, a) => t + Math.round(Number(a) * 10000), 0) / 10000

type Movement = { accountType: string; debit: number | string; credit: number | string }

export function performance(rows: Movement[]) {
  const of = (type: string, sign: number) => sum(rows.filter((r) => r.accountType === type).flatMap((r) => [sign * Number(r.debit), -sign * Number(r.credit)]))
  const revenue = of('revenue', -1), expense = of('expense', 1)
  return { revenue, expense, net: sum([revenue, -expense]) }
}

/** Up to `count` periods ending with the current one, oldest first. */
export function recentPeriods<P extends { id: string; startDate: string }>(periods: P[], currentId: string, count: number): P[] {
  const inOrder = [...periods].sort((a, b) => a.startDate.localeCompare(b.startDate))
  const at = inOrder.findIndex((p) => p.id === currentId)
  return inOrder.slice(Math.max(0, at + 1 - count), at + 1)
}

const month = (iso: string, options: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat('en-GB', { ...options, timeZone: 'UTC' }).format(new Date(`${iso}T00:00:00Z`))
const daysBetween = (from: string, to: string) => (Date.parse(to) - Date.parse(from)) / 86_400_000

/** Journals in the order given, under the headings they are listed by. */
export function groupJournals<J extends { status: string; accountingDate: string; amount: number | string }>(journals: J[], today: string) {
  const titleOf = (j: J) => {
    if (j.status === 'draft') return 'Drafts'
    const age = daysBetween(j.accountingDate, today)
    if (age >= 0 && age < 7) return 'Last 7 days'
    return j.accountingDate.slice(0, 7) === today.slice(0, 7)
      ? `Earlier in ${month(today, { month: 'long' })}`
      : month(j.accountingDate, { month: 'long', year: 'numeric' })
  }
  const groups = new Map<string, J[]>()
  for (const j of journals) groups.set(titleOf(j), [...(groups.get(titleOf(j)) ?? []), j])
  return [...groups].map(([title, rows]) => ({ title, rows, total: sum(rows.map((r) => r.amount)) }))
}

export const daysLeft = (endDate: string, today: string) => Math.max(0, daysBetween(today, endDate))
