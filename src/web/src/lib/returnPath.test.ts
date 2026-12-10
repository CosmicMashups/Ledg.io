import { describe, expect, it } from 'vitest'
import { returnPath } from './returnPath'

describe('S2-1 only a page of this app is a return address', () => {
  it.each(['/journals', '/journals?status=draft', '/reports/trial-balance#x'])('keeps %s', (p) => expect(returnPath(p)).toBe(p))
  it.each([null, '', 'journals', '//evil.example', '/\\evil.example', 'https://evil.example', '/\t/evil.example', '/sign-in', '/sign-in?next=/x'])(
    'sends %j home', (p) => expect(returnPath(p)).toBe('/'))
})
