import { describe, expect, it } from 'vitest'
import { blankLine, faultsByLine, formatAmount, parseAmount, parseDate, parsePaste, problems, toInput, totals } from './journal'

const accounts = [{ id: 'a1', code: '1000' }, { id: 'a2', code: '4000' }]

describe('S4-1 dates', () => {
  it.each([['12/10/2026', '2026-12-10'], ['10 Dec', '2026-12-10'], ['10 dec 2025', '2025-12-10'], ['2026-12-10', '2026-12-10'], ['10 December 2026', '2026-12-10']])(
    'reads %s', (typed, iso) => expect(parseDate(typed, '2026-03-01')).toBe(iso))
  it.each(['', '31/12/2026', '2/30/2026', '10 Foo', 'tomorrow'])('refuses "%s"', (typed) => expect(parseDate(typed, '2026-03-01')).toBeUndefined())
})

describe('S4-2 amounts', () => {
  it('reads separators and keeps what the server keeps', () => {
    expect(parseAmount('45,000.00')).toBe(450000000n)
    expect(parseAmount(' 1000.5 ')).toBe(10005000n)
    expect(parseAmount('')).toBe(0n)
    for (const bad of ['-1', 'abc', '1.23456', '1,00', '1000000000000']) expect(parseAmount(bad), bad).toBeUndefined()
  })
  it('shows two decimals, or more when there are more', () => {
    expect(formatAmount(450000000n)).toBe('45,000.00')
    expect(formatAmount(12345n)).toBe('1.2345')
    expect(formatAmount(-5000n)).toBe('(0.50)')
  })
})

describe('S4-3 totals', () => {
  const line = (debit: string, credit: string, extra = {}) => ({ ...blankLine(), accountId: 'a1', debit, credit, ...extra })
  it('adds exactly', () => {
    const t = totals([line('0.1', ''), line('0.2', ''), line('', '0.3')], 'PHP')
    expect([t.debit, t.credit, t.difference]).toEqual([3000n, 3000n, 0n])
  })
  it('translates foreign lines as the server does', () => {
    expect(totals([line('10', '', { currency: 'USD', rate: '58.1255' })], 'PHP').debit).toBe(5812600n)
  })
  it('takes a rounding line as it is', () => {
    expect(totals([line('0.01', '', { isRounding: true, currency: 'USD', rate: '1' })], 'PHP').debit).toBe(100n)
  })
})

describe('S4-4 what is sent', () => {
  it('leaves out empty lines and keeps rounding and currency', () => {
    expect(toInput([{ ...blankLine(), accountId: 'a1', debit: '1,000.00' }, blankLine()], 'PHP'))
      .toEqual([{ accountId: 'a1', debit: 1000, credit: 0, currency: 'PHP', rate: 1, isRounding: false }])
  })
  it('names what is wrong beside its line', () => {
    const wrong = problems([{ ...blankLine(), debit: '5' }, { ...blankLine(), accountId: 'a1', debit: '5', credit: '5' }, blankLine(),
      { ...blankLine(), accountId: 'a1', debit: '5', currency: 'USD', rate: '' }], 'PHP')
    expect(wrong).toEqual(['Choose an account.', 'Enter a debit or a credit, not both.', '', 'Enter the exchange rate.'])
  })
})

describe('S4-5 pasting from a spreadsheet', () => {
  it('reads code, optional name, debit and credit, and skips a heading', () => {
    const lines = parsePaste('Code\tName\tDebit\tCredit\r\n1000\tCash\t1,000.00\t\r\n4000\tSales\t\t1,000.00\r\n', accounts)!
    expect(lines.map((l) => [l.accountId, l.debit, l.credit, l.fault])).toEqual([['a1', '1,000.00', '', undefined], ['a2', '', '1,000.00', undefined]])
  })
  it('marks bad rows and keeps them', () => {
    const lines = parsePaste('9999\t5\t\n1000\tfive\t', accounts)!
    expect(lines.map((l) => l.fault)).toEqual(['No account has the code 9999.', '"five" is not an amount.'])
  })
  it('leaves ordinary text to the field', () => expect(parsePaste('1,000.00', accounts)).toBeUndefined())
})

describe('S6-10 a fault is placed beside its line', () => {
  const lines = [{ ...blankLine(), accountId: 'a1' }, blankLine(), { ...blankLine(), accountId: 'a2' }]
  it('by line number, counting only lines that are sent', () =>
    expect(faultsByLine(['Line 2 needs the functional rate.'], lines, accounts)).toEqual(['', '', 'Line 2 needs the functional rate.']))
  it('by account code', () =>
    expect(faultsByLine(['Account 1000 has child accounts.'], lines, accounts)).toEqual(['Account 1000 has child accounts.', '', '']))
  it('leaves faults of the whole journal alone', () => expect(faultsByLine(['The journal does not balance.'], lines, accounts)).toEqual(['', '', '']))
})

it('an amount a number cannot carry exactly is refused', () => {
  expect(parseAmount('99,999,999,999.9999')).toBe(999999999999999n)
  expect(parseAmount('100000000000')).toBeUndefined()
  expect(parseAmount('900719925474.0993')).toBeUndefined()
})
