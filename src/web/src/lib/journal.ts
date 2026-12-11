// Money here is a whole number of ten-thousandths, the finest the server keeps, so sums are exact.

export type Line = { key: string; accountId: string; debit: string; credit: string; currency: string; rate: string; isRounding: boolean; fault?: string }

export const blankLine = (): Line => ({ key: crypto.randomUUID(), accountId: '', debit: '', credit: '', currency: '', rate: '', isRounding: false })
export const isBlank = (l: Line) => !l.accountId && !l.debit.trim() && !l.credit.trim() && !l.fault

const months = ['jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec']
const monthNames = ['january', 'february', 'march', 'april', 'may', 'june', 'july', 'august', 'september', 'october', 'november', 'december']

/** "12/10/2026" (month first), "10 Dec" (this year) or "2026-12-10", as yyyy-mm-dd. */
export function parseDate(typed: string, today: string): string | undefined {
  const text = typed.trim().toLowerCase()
  let year: number, month: number, day: number
  let m
  if ((m = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(text))) [year, month, day] = [+m[1], +m[2], +m[3]]
  else if ((m = /^(\d{1,2})\/(\d{1,2})\/(\d{4})$/.exec(text))) [month, day, year] = [+m[1], +m[2], +m[3]]
  else if ((m = /^(\d{1,2}) ([a-z]+)(?: (\d{4}))?$/.exec(text))) {
    const name = m[2]
    month = (months.includes(name) ? months.indexOf(name) : monthNames.indexOf(name)) + 1
    ;[day, year] = [+m[1], m[3] ? +m[3] : +today.slice(0, 4)]
  } else return
  const date = new Date(Date.UTC(year, month - 1, day))
  if (date.getUTCMonth() !== month - 1 || date.getUTCDate() !== day) return
  return date.toISOString().slice(0, 10)
}

function scaled(text: string, places: number): bigint | undefined {
  const m = /^(\d{1,3}(?:,\d{3})+|\d+)?(?:\.(\d*))?$/.exec(text.trim())
  if (!m || (!m[1] && !m[2]) || (m[2]?.length ?? 0) > places) return
  return BigInt((m[1] ?? '0').replaceAll(',', '') + (m[2] ?? '').padEnd(places, '0'))
}

/** Nothing typed is zero; undefined is not an amount the server would take. */
export function parseAmount(text: string): bigint | undefined {
  if (!text.trim()) return 0n
  const value = scaled(text, 4)
  // 15 digits is what a JSON number carries exactly; a larger amount would be rounded on the way to the server
  return value !== undefined && value < 10n ** 15n ? value : undefined
}

export function formatAmount(value: bigint): string {
  const size = value < 0n ? -value : value
  const whole = (size / 10000n).toString().replace(/\B(?=(\d{3})+$)/g, ',')
  const part = (size % 10000n).toString().padStart(4, '0').replace(/0{1,2}$/, '')
  return value < 0n ? `(${whole}.${part})` : `${whole}.${part}`
}

const foreign = (l: Line, home: string) => !l.isRounding && !!l.currency && l.currency !== home

/** The amount in the company's currency, rounded to centavos as the server rounds. */
function translated(l: Line, text: string, home: string): bigint {
  const amount = parseAmount(text) ?? 0n
  if (!foreign(l, home)) return amount
  const rate = scaled(l.rate, 8) ?? 0n
  return ((amount * rate + 5n * 10n ** 9n) / 10n ** 10n) * 100n
}

export function totals(lines: Line[], home: string) {
  let debit = 0n, credit = 0n
  for (const l of lines) {
    debit += translated(l, l.debit, home)
    credit += translated(l, l.credit, home)
  }
  return { debit, credit, difference: debit - credit }
}

/** What stops each line from being saved; empty when nothing does. */
export function problems(lines: Line[], home: string): string[] {
  return lines.map((l) => {
    if (isBlank(l)) return ''
    if (l.fault) return l.fault
    if (!l.accountId) return 'Choose an account.'
    const debit = parseAmount(l.debit), credit = parseAmount(l.credit)
    if (debit === undefined || credit === undefined) return 'That is not an amount.'
    if (debit && credit) return 'Enter a debit or a credit, not both.'
    if (!debit && !credit) return 'Enter an amount.'
    if (l.currency && !/^[A-Z]{3}$/.test(l.currency)) return 'A currency is three letters.'
    if (foreign(l, home) && !scaled(l.rate, 8)) return 'Enter the exchange rate.'
    return ''
  })
}

/** The server names a line by its number or its account code, inside the message. */
export function faultsByLine(faults: string[], lines: Line[], accounts: { id: string; code: string }[]): string[] {
  let sent = 0
  return lines.map((l) => {
    if (isBlank(l)) return ''
    const number = ++sent
    const code = accounts.find((a) => a.id === l.accountId)?.code
    return faults.filter((f) => f.startsWith(`Line ${number} `) || (!!code && f.startsWith(`Account ${code} `))).join(' ')
  })
}

export function toInput(lines: Line[], home: string) {
  return lines.filter((l) => !isBlank(l)).map((l) => ({
    accountId: l.accountId,
    debit: Number(parseAmount(l.debit)) / 10000,
    credit: Number(parseAmount(l.credit)) / 10000,
    currency: l.currency || home,
    rate: foreign(l, home) ? Number(l.rate) : 1,
    isRounding: l.isRounding,
  }))
}

/** Rows copied from a spreadsheet: account code, anything, debit, credit. Undefined for ordinary text. */
export function parsePaste(text: string, accounts: { id: string; code: string }[]): Line[] | undefined {
  if (!/[\t\n]/.test(text.trim())) return
  const rows = text.split(/\r?\n/).filter((r) => r.trim()).map((r) => r.split('\t').map((c) => c.trim()))
  if (rows.length && rows[0].every((c) => !/\d/.test(c))) rows.shift()
  return rows.map((cells) => {
    const line = blankLine()
    if (cells.length < 3) return { ...line, fault: 'A row needs an account code, a debit and a credit.' }
    const code = cells[0]
    const [debit, credit] = cells.slice(-2)
    const account = accounts.find((a) => a.code.toLowerCase() === code.toLowerCase())
    const bad = [debit, credit].find((v) => parseAmount(v) === undefined)
    return {
      ...line, accountId: account?.id ?? '', debit, credit,
      fault: !account ? `No account has the code ${code}.` : bad !== undefined ? `"${bad}" is not an amount.` : undefined,
    }
  })
}
