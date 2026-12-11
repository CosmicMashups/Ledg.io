import { expect, test } from '@playwright/test'

// The identity project and the API are stood in; the app is real.
const project = 'https://stub.supabase.co'
const jwt = ['{"alg":"HS256"}', JSON.stringify({ sub: 'u1', aal: 'aal2', amr: [], exp: 4102444800 }), 'sig']
  .map((p) => Buffer.from(p).toString('base64url')).join('.')

test('S6-10 an upload that never finished on a posted journal can be removed', async ({ page }) => {
  const user = { id: 'u1', aud: 'authenticated', email: 'ana@example.test', factors: [{ id: 'f1', factor_type: 'totp', status: 'verified' }] }
  const session = { access_token: jwt, refresh_token: 'r', token_type: 'bearer', expires_in: 3600, expires_at: 4102444800, user }
  const file = (id: string, fileName: string, status: string) => ({ id, fileName, contentType: 'application/pdf', size: 4, status })
  await page.route('**/config.json', (r) => r.fulfill({ json: { supabaseUrl: project, publishableKey: 'sb_publishable_stub' } }))
  await page.route(`${project}/auth/v1/**`, (r) => r.fulfill({ json: r.request().url().includes('/user') ? user : session }))
  await page.route('**/api/**', (r) => {
    const path = new URL(r.request().url()).pathname.replace('/api/entities/e1', '')
    const reply = (json: unknown) => r.fulfill({ json })
    if (path === '/api/me') return reply({ id: 'm1', isAdmin: false, entities: [{ legalEntityId: 'e1', roles: ['preparer'] }] })
    if (path === '/api/entities') return reply([{ id: 'e1', legalName: 'Example Trading Company', functionalCurrency: 'PHP', makerChecker: false }])
    if (path === '/periods' || path === '/accounts') return reply([])
    if (path === '/journals') return reply({ total: 0, page: 1, pageSize: 10, journals: [] })
    return reply({
      id: 'j1', status: 'posted', journalNumber: 14, version: 3, accountingDate: '2026-12-09', description: 'Office rent', lines: [], references: [],
      attachments: [file('f1', 'kept.pdf', 'attached'), file('f2', 'broken.pdf', 'pending')],
    })
  })
  await page.goto('/sign-in')
  await page.getByLabel('Email').fill('ana@example.test')
  await page.getByLabel('Password').fill('stub-password')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { name: 'Overview' })).toBeVisible()
  await page.goto('/journals/j1')
  await expect(page.getByRole('button', { name: 'Remove broken.pdf' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Remove kept.pdf' })).toHaveCount(0)
})
