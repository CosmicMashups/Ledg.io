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

async function draft(page: import('@playwright/test').Page) {
  const user = { id: 'u1', aud: 'authenticated', email: 'ana@example.test', factors: [{ id: 'f1', factor_type: 'totp', status: 'verified' }] }
  const session = { access_token: jwt, refresh_token: 'r', token_type: 'bearer', expires_in: 3600, expires_at: 4102444800, user }
  const company = (id: string, legalName: string) => ({ id, legalName, functionalCurrency: 'PHP', makerChecker: false })
  await page.route('**/config.json', (r) => r.fulfill({ json: { supabaseUrl: project, publishableKey: 'sb_publishable_stub' } }))
  await page.route(`${project}/auth/v1/**`, (r) => r.fulfill({ json: r.request().url().includes('/user') ? user : session }))
  await page.route('**/api/**', (r) => {
    const path = new URL(r.request().url()).pathname.replace('/api/entities/e1', '')
    const reply = (json: unknown) => r.fulfill({ json })
    if (path === '/api/me') return reply({ id: 'm1', isAdmin: false, entities: ['e1', 'e2'].map((legalEntityId) => ({ legalEntityId, roles: ['preparer'] })) })
    if (path === '/api/entities') return reply([company('e1', 'First Company'), company('e2', 'Second Company')])
    if (path.endsWith('/periods') || path.endsWith('/accounts')) return reply([])
    if (path.endsWith('/journals')) return reply({ total: 0, page: 1, pageSize: 10, journals: [] })
    if (path === '/attachments/f1/download') return reply({ url: `${project}/storage/v1/object/sign/receipt.pdf?token=t` })
    return reply({
      id: 'j1', status: 'draft', version: 3, accountingDate: '2026-12-09', description: 'Office rent', lines: [], references: [],
      attachments: [{ id: 'f1', fileName: 'receipt.pdf', contentType: 'application/pdf', size: 4, status: 'attached' }],
    })
  })
  await page.route(`${project}/storage/**`, (r) => r.fulfill({ body: 'file', headers: { 'content-disposition': 'attachment; filename="receipt.pdf"' } }))
  await page.goto('/sign-in')
  await page.getByLabel('Email').fill('ana@example.test')
  await page.getByLabel('Password').fill('stub-password')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { name: 'Overview' })).toBeVisible()
  await page.evaluate(() => { history.pushState(null, '', '/journals/j1'); dispatchEvent(new PopStateEvent('popstate')) })
  await expect(page.getByRole('button', { name: 'Download receipt.pdf' })).toBeVisible()
}

test('S6-11 a document downloads, and a download that cannot start says so', async ({ page }) => {
  await draft(page)
  const saved = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Download receipt.pdf' }).click()
  expect((await saved).suggestedFilename()).toBe('receipt.pdf')
  await page.route('**/attachments/f1/download', (r) => r.abort())
  await page.getByRole('button', { name: 'Download receipt.pdf' }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'Check your connection' })).toBeVisible()
})

test('S7-1 leaving with unsaved changes asks first', async ({ page }) => {
  await draft(page)
  // false: nothing has changed yet, so leaving is not held up
  const held = () => page.evaluate(() => !dispatchEvent(new Event('beforeunload', { cancelable: true })))
  expect(await held()).toBe(false)
  await page.getByLabel('Description').fill('Changed')
  expect(await held()).toBe(true)
  const asked: string[] = []
  page.on('dialog', (d) => { asked.push(d.message()); d.dismiss() })
  await page.getByRole('combobox', { name: 'Company' }).selectOption('e2')
  await expect(page.getByRole('combobox', { name: 'Company' })).toHaveValue('e1')
  expect(asked).toEqual([expect.stringContaining('not saved to the server')])
})
