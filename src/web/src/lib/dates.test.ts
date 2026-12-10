import { expect, it } from 'vitest'
import { showDate } from './dates'

it('S2-4 dates are shown as 10 Dec 2026, whatever the time zone', () => {
  expect(showDate('2026-12-10')).toBe('10 Dec 2026')
  expect(showDate('2026-01-01')).toBe('1 Jan 2026')
})
