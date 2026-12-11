import AxeBuilder from '@axe-core/playwright'
import { expect, type Page, test } from '@playwright/test'
import { smallTargets } from './targets'

// The identity project and the API are stood in; the app and its libraries are real.
const project = 'https://stub.supabase.co'
const jwt = (aal: string) => ['{"alg":"HS256"}', JSON.stringify({ sub: 'u1', aal, amr: [], exp: 4102444800 }), 'sig']
  .map((p) => Buffer.from(p).toString('base64url')).join('.')

type Sent = { method: string; path: string; body: string; key?: string }

const choice = (key: string, group: string, label: string, options: [string, string][]) =>
  ({ key, group, label, kind: 'choice', options: options.map(([value, text]) => ({ value, label: text })) })
const entry = (id: string, setting: string, value: string, effectiveFrom: string, inForce: boolean) =>
  ({ id, setting, value, effectiveFrom, inForce, note: null, savedBy: 'ana@example.test', savedAt: '2026-01-08T02:00:00Z', withdrawnAt: null, withdrawReason: null })
const yesNo: [string, string][] = [['yes', 'Yes'], ['no', 'No']]
const profile = {
  on: '2026-12-11',
  definitions: [
    choice('legal_form', 'Business', 'Legal form', [['corporation', 'Corporation']]),
    choice('business_tax', 'Tax', 'Business tax', [['vat', 'VAT'], ['percentage', 'Percentage tax']]),
    choice('top_withholding_agent', 'Tax', 'Top Withholding Agent', yesNo),
    { key: 'rdo', group: 'Tax', label: 'BIR district office', kind: 'text', options: [] },
  ],
  entries: [entry('t1', 'business_tax', 'percentage', '2024-01-01', true), entry('l1', 'legal_form', 'corporation', '2024-01-08', true)],
  figures: [{ id: 'f1', fiscalYear: 2025, totalAssets: 12500000, totalLiabilities: 4300000, landAmount: null, grossSales: 3450000, netTaxableIncome: -25000,
    isFinal: true, note: null, savedAt: '2026-04-01T02:00:00Z', withdrawnAt: null, withdrawReason: null, inForce: true }],
  locations: [{ id: 'o1', name: 'Head office', city: 'Pasig City', isHeadOffice: true, openedOn: '2024-01-08', closedOn: null }],
  registeredOn: '2024-01-08', operationsBeganOn: null, closedOn: null,
  warnings: ['Gross sales for 2025 are above 3,000,000 pesos and the company is not recorded as VAT-registered. Check whether it must register for VAT.'],
}

async function stub(page: Page, { stale = false } = {}) {
  const sent: Sent[] = []
  let needsCode = stale
  let verified = 0
  const user = { id: 'u1', aud: 'authenticated', email: 'ana@example.test', factors: [{ id: 'f1', factor_type: 'totp', status: 'verified' }] }
  const session = (aal: string) => ({ access_token: jwt(aal), refresh_token: 'r', token_type: 'bearer', expires_in: 3600, expires_at: 4102444800, user })
  const account = (id: string, code: string, name: string, parentId: string | null = null) =>
    ({ id, code, name, accountType: 'asset', normalBalance: 'debit', isContra: false, parentId, isActive: true, description: 'Kept' })
  await page.route('**/config.json', (r) => r.fulfill({ json: { supabaseUrl: project, publishableKey: 'sb_publishable_stub' } }))
  await page.route(`${project}/auth/v1/**`, (route) => {
    const path = new URL(route.request().url()).pathname.replace('/auth/v1', '')
    if (path === '/token') return route.fulfill({ json: session('aal1') })
    if (path === '/user') return route.fulfill({ json: user })
    if (path.endsWith('/challenge')) return route.fulfill({ json: { id: 'c1', type: 'totp', expires_at: 4102444800 } })
    if (path.endsWith('/verify')) {
      if (++verified > 1) needsCode = false   // the first is the sign-in itself
      return route.fulfill({ json: session('aal2') })
    }
    return route.fulfill({ json: {} })
  })
  await page.route('**/api/**', (route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname + new URL(request.url()).search
    const method = request.method()
    const reply = (json: unknown) => route.fulfill({ json })
    if (path === '/api/me') return reply({ id: 'm1', isAdmin: true, entities: [] })
    if (method !== 'GET') {
      sent.push({ method, path, body: request.postData() ?? '', key: request.headers()['idempotency-key'] })
      if (needsCode) return route.fulfill({ status: 403, json: { title: 'mfa_required', detail: 'Sign in again with your second factor.' } })
      if (path.includes('/import')) return request.postData()!.includes('bad')
        ? route.fulfill({ status: 400, json: { errors: [{ line: 2, message: 'Unknown account type.' }] } })
        : reply({ accounts: 2, preview: path.includes('dryRun=true') })
      if (path.endsWith('/accounts')) return route.fulfill({ status: 409, json: { title: 'duplicate', detail: 'The change conflicts with existing data or rules.' } })
      return reply({ id: 'new' })
    }
    if (path === '/api/entities') return reply([{ id: 'e1', legalName: 'Example Trading Company', functionalCurrency: 'PHP', makerChecker: false, tin: null, vatRegistered: null }])
    if (path.includes('/profile')) return reply(profile)
    if (path.endsWith('/periods')) return reply([{ id: 'p1', fiscalYear: 2026, startDate: '2026-01-01', endDate: '2026-01-31', status: 'open' }])
    if (path.endsWith('/accounts')) return reply([account('a1', '1000', 'Cash'), account('a2', '1010', 'Petty cash', 'a1')])
    if (path === '/api/users') return reply([
      { id: 'm1', subject: 'u1', email: 'ana@example.test', isAdmin: true, isDisabled: false },
      { id: 'm2', subject: 'u2', email: 'ben@example.test', isAdmin: false, isDisabled: false },
    ])
    if (path.endsWith('/members')) return reply([{ userId: 'm2', email: 'ben@example.test', role: 'preparer' }])
    return reply([])
  })
  return sent
}

async function open(page: Page, path: string) {
  await page.goto(path)
  await page.getByLabel('Email').fill('ana@example.test')
  await page.getByLabel('Password').fill('right')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByLabel('6-digit code').fill('123456')
  await page.getByRole('button', { name: 'Verify' }).click()
}

test('CP-W1 a setting is set from the pane with its date, and withdrawn with a reason', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/settings/profile')
  await expect(page).toHaveURL(/profile\/business$/)
  await page.getByRole('navigation', { name: 'Company profile' }).getByRole('link', { name: /^Tax/ }).click()
  await expect(page.getByRole('link', { name: 'Tax 2 not set' })).toBeVisible()
  await page.getByRole('button', { name: 'Set Top Withholding Agent' }).click()
  const pane = page.getByRole('complementary', { name: 'Top Withholding Agent' })
  await pane.getByLabel('Value').selectOption('yes')
  await pane.getByLabel('Took effect on').fill('2026-01-01')
  await pane.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByText('Top Withholding Agent saved')).toBeVisible()
  expect(JSON.parse(sent[0].body)).toEqual({ setting: 'top_withholding_agent', value: 'yes', effectiveFrom: '2026-01-01', note: null })
  expect(sent[0].key).toBeTruthy()

  await page.getByRole('button', { name: 'Change Business tax' }).click()
  const withdraw = page.getByRole('button', { name: 'Withdraw Percentage tax from 1 Jan 2024' })
  await withdraw.click()
  const dialog = page.getByRole('dialog', { name: 'Withdraw this entry?' })
  await dialog.getByRole('button', { name: 'Withdraw' }).click()
  await expect(dialog.getByText('Give the reason.')).toBeVisible()
  // Escape closes the question only, not the pane behind it
  await page.keyboard.press('Escape')
  await expect(page.getByRole('complementary', { name: 'Business tax' })).toBeVisible()
  await withdraw.click()
  await dialog.getByLabel('Reason').fill('Wrong date')
  await dialog.getByRole('button', { name: 'Withdraw' }).click()
  await expect(page.getByText('Entry withdrawn')).toBeVisible()
  expect(sent[1].path).toBe('/api/entities/e1/profile/entries/t1/withdraw')
})

for (const section of ['tax', 'figures', 'locations', 'dates'])
  test(`CP-W2 ${section} has no serious accessibility findings or small targets`, async ({ page }) => {
    await stub(page)
    await open(page, `/settings/profile/${section}`)
    await expect(page.getByRole('navigation', { name: 'Company profile' })).toBeVisible()
    if (section === 'tax') await page.getByRole('button', { name: 'Change Business tax' }).click()
    await page.waitForTimeout(500)
    for (const theme of ['light', 'dark']) {
      await page.evaluate((t) => (document.documentElement.dataset.theme = t), theme)
      // React Aria's hidden announcer can still name the sign-in button that has gone
      const found = await new AxeBuilder({ page }).exclude('[data-live-announcer]').analyze()
      expect(found.violations.filter((v) => v.impact === 'serious' || v.impact === 'critical')).toEqual([])
      await page.screenshot({ path: `test-results/profile-${section}-${theme}.png` })
    }
    expect(await smallTargets(page, 24)).toEqual([])
  })
