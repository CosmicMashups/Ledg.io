import AxeBuilder from '@axe-core/playwright'
import { expect, type Page, test } from '@playwright/test'
import { smallTargets } from './targets'

// The identity project, storage and the API are stood in; the app and its libraries are real.
const project = 'https://stub.supabase.co'
const jwt = ['{"alg":"HS256"}', JSON.stringify({ sub: 'u1', aal: 'aal2', amr: [], exp: 4102444800 }), 'sig']
  .map((p) => Buffer.from(p).toString('base64url')).join('.')

type World = { roles?: string[]; drafts?: boolean; verify?: string; uploadFails?: boolean }
type Sent = { method: string; path: string; body: string; key?: string }

async function stub(page: Page, { roles = ['preparer', 'approver'], drafts = true, verify = 'OK', uploadFails = false }: World = {}) {
  const sent: Sent[] = []
  let periodStatus = 'open'
  let files: object[] = []
  const user = { id: 'u1', aud: 'authenticated', email: 'ana@example.test', factors: [{ id: 'f1', factor_type: 'totp', status: 'verified' }] }
  const session = { access_token: jwt, refresh_token: 'r', token_type: 'bearer', expires_in: 3600, expires_at: 4102444800, user }
  const account = (id: string, code: string, name: string) => ({ id, code, name, accountType: 'asset', normalBalance: 'debit', isContra: false, parentId: null, isActive: true })
  const row = (accountId: string, code: string, name: string, accountType: string, debit: number, credit: number) =>
    ({ accountId, code, name, accountType, openingBalance: 0, debit, credit, closingBalance: debit - credit })
  const listed = (id: string, status: string, description: string) =>
    ({ id, status, accountingDate: '2026-12-09', journalNumber: status === 'posted' ? 14 : null, description, amount: 500, reversed: false })
  await page.route('**/config.json', (r) => r.fulfill({ json: { supabaseUrl: project, publishableKey: 'sb_publishable_stub' } }))
  await page.route(`${project}/auth/v1/**`, (route) => route.fulfill({ json: route.request().url().includes('/user') ? user : session }))
  await page.route(`${project}/storage/**`, (route) => {
    sent.push({ method: route.request().method(), path: 'storage', body: route.request().postData() ?? '' })
    return route.fulfill({ status: uploadFails ? 500 : 200, json: {} })
  })
  await page.route('**/api/**', (route) => {
    const request = route.request()
    const url = new URL(request.url())
    const path = url.pathname.replace('/api/entities/e1', '') + url.search
    const method = request.method()
    const reply = (json: unknown) => route.fulfill({ json })
    if (path === '/api/me') return reply({ id: 'm1', isAdmin: false, entities: [{ legalEntityId: 'e1', roles }] })
    if (path === '/api/entities') return reply([{ id: 'e1', legalName: 'Example Trading Company', functionalCurrency: 'PHP', makerChecker: false }])
    if (method !== 'GET') {
      sent.push({ method, path, body: request.postData() ?? '', key: request.headers()['idempotency-key'] })
      if (path.endsWith('/close')) { periodStatus = 'closed'; return reply({ digest: { ledgerSeq: 7, ledgerHash: 'ab', auditSeq: 9, auditHash: 'cd' } }) }
      if (path.endsWith('/reopen')) periodStatus = 'open'
      if (path === '/journals/j1/attachments') { files = [{ id: 'f1', fileName: 'receipt.pdf', contentType: 'application/pdf', size: 4, status: 'pending' }]; return reply({ id: 'f1' }) }
      if (path.endsWith('/upload-url')) return reply({ url: `${project}/storage/v1/object/upload/sign/x?token=t` })
      if (path.endsWith('/complete')) files = files.map((f) => ({ ...f, status: 'attached' }))
      return reply({ id: 'j1', result: null })
    }
    if (path === '/periods') return reply([{ id: 'p1', fiscalYear: 2026, startDate: '2026-12-01', endDate: '2026-12-31', status: periodStatus }])
    if (path === '/accounts') return reply([account('a1', '1000', 'Cash'), account('a2', '4000', 'Sales')])
    if (path.startsWith('/journals?')) {
      const draft = url.searchParams.get('status') === 'draft'
      const journals = draft ? (drafts ? [listed('j1', 'draft', 'Office rent')] : []) : [listed('j9', 'posted', 'Cash sale')]
      return reply({ total: journals.length, page: 1, pageSize: 10, journals })
    }
    if (path.startsWith('/journals/')) return reply({ id: 'j1', status: 'draft', version: 3, accountingDate: '2026-12-09', description: 'Office rent', lines: [], references: [], attachments: files })
    if (path.startsWith('/reports/trial-balance/export')) return route.fulfill({ body: 'Account Code\n1000\n', contentType: 'text/csv' })
    if (path.startsWith('/reports/trial-balance')) return reply({
      asOf: 7, currency: 'PHP', from: '2026-12-01', to: '2026-12-31', unclosedEarnings: 0,
      rows: [row('a1', '1000', 'Cash', 'asset', 45000, 0), row('a2', '4000', 'Sales', 'revenue', 0, 45000)],
      totalsByType: { asset: 45000, liability: 0, equity: 0, revenue: -45000, expense: 0 },
      totals: { openingBalance: 0, debit: 45000, credit: 45000, closingBalance: 0 },
    })
    if (path.startsWith('/reports/general-ledger')) return reply({
      asOf: 7, code: '1000', name: 'Cash', currency: 'PHP', openingBalance: 0, debit: 45000, credit: 0, closingBalance: 45000, total: 1, page: 1, pageSize: 100,
      rows: [{ journalId: 'j9', journalNumber: 14, date: '2026-12-09', description: 'Cash sale', lineNo: 1, debit: 45000, credit: 0, balance: 45000 }],
    })
    if (path.startsWith('/reports/changes-since-close')) return reply({ asOf: 7, lastClose: null, total: 0, page: 1, pageSize: 100, journals: [] })
    if (path.startsWith('/verify')) return reply({ ledger: verify, audit: 'OK', documents: 'OK' })
    return reply([])
  })
  return sent
}

async function open(page: Page, path: string) {
  await page.goto(path)
  await page.getByLabel('Email').fill('ana@example.test')
  await page.getByLabel('Password').fill('right')
  await page.getByRole('button', { name: 'Sign in' }).click()
}

test('S5-1 the overview shows work to do and totals in their natural sign', async ({ page }) => {
  await stub(page)
  await open(page, '/')
  await expect(page.getByRole('link', { name: 'Office rent' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Cash sale' })).toBeVisible()
  await expect(page.getByText('Trial balance balances')).toBeVisible()
  await expect(page.getByRole('definition').filter({ hasText: '45,000.00' }).first()).toBeVisible()
  await expect(page.getByRole('row', { name: 'Revenue 45,000.00' })).toBeVisible()
})

test('S5-2 drafts block a close and are shown first', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/periods')
  await page.getByRole('button', { name: /^Close \d/ }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'before closing' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Office rent' })).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(sent).toHaveLength(0)
})

test('S5-3 closing confirms the company and hands over the digest; reopening needs a reason', async ({ page }) => {
  const sent = await stub(page, { drafts: false })
  await open(page, '/periods')
  await page.getByRole('button', { name: /^Close \d/ }).click()
  const close = page.getByRole('dialog', { name: 'Close this period?' })
  await expect(close).toContainText('Example Trading Company')
  await close.getByRole('button', { name: 'Close period' }).click()
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Download digest' }).click()
  expect((await download).suggestedFilename()).toBe('digest-2026-12-31.json')

  await page.getByRole('button', { name: /^Reopen \d/ }).click()
  const reopen = page.getByRole('dialog', { name: 'Reopen this period?' })
  await reopen.getByRole('button', { name: 'Reopen period' }).click()
  await expect(reopen.getByRole('alert')).toContainText('reason')
  await reopen.getByRole('textbox', { name: 'Reason' }).fill('Late invoice')
  await reopen.getByRole('button', { name: 'Reopen period' }).click()
  await expect(page.getByRole('button', { name: /^Close \d/ })).toBeVisible()
  const last = sent.at(-1)!
  expect([last.path, JSON.parse(last.body)]).toEqual(['/periods/p1/reopen', { reason: 'Late invoice' }])
  expect(last.key).toBeTruthy()
})

test('S5-4 a preparer cannot close', async ({ page }) => {
  await stub(page, { roles: ['preparer'] })
  await open(page, '/periods')
  await expect(page.getByRole('cell', { name: '31 Dec 2026' })).toBeVisible()
  await expect(page.getByRole('button', { name: /^(Close|Reopen) \d/ })).toHaveCount(0)
})

test('S5-5 the trial balance drills into the ledger and the ledger into the journal', async ({ page }) => {
  await stub(page)
  await open(page, '/reports')
  await expect(page.getByRole('row', { name: /^Total (?!assets|revenue)/ })).toContainText('45,000.00')
  await expect(page.getByRole('row', { name: /4000 Sales/ })).toContainText('(45,000.00)')
  await page.getByRole('link', { name: '1000 Cash' }).click()
  await expect(page).toHaveURL(/general-ledger\?account=a1&from=2026-12-01&to=2026-12-31/)
  await page.getByRole('link', { name: 'GJ-14' }).click()
  await expect(page).toHaveURL(/\/journals\/j9$/)
})

test('S5-6 an export is fetched with the sign-in and saved as a file', async ({ page }) => {
  await stub(page)
  await open(page, '/reports')
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'XLSX' }).click()
  expect((await download).suggestedFilename()).toBe('trial-balance.xlsx')
  await expect(page.getByRole('button', { name: 'CSV' })).toBeVisible()
})

test('S5-7 verifying says plainly what is intact and what is not', async ({ page }) => {
  await stub(page, { verify: 'BROKEN at sequence 3' })
  await open(page, '/reports/verify')
  await page.getByRole('button', { name: 'Verify books' }).click()
  await expect(page.getByRole('listitem').filter({ hasText: 'Ledger' })).toContainText('Problem: BROKEN at sequence 3')
  await expect(page.getByRole('listitem').filter({ hasText: 'Audit trail' })).toContainText('Intact')
})

const pdf = { name: 'receipt.pdf', mimeType: 'application/pdf', buffer: Buffer.from('test') }

test('S5-8 a document is declared, uploaded and completed', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/journals/j1')
  await page.getByLabel('Add a document').setInputFiles(pdf)
  await expect(page.getByText('Document attached')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Download receipt.pdf' })).toBeVisible()
  expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual([
    'POST /journals/j1/attachments', 'POST /attachments/f1/upload-url', 'PUT storage', 'POST /attachments/f1/complete'])
  expect(JSON.parse(sent[0].body)).toEqual({ fileName: 'receipt.pdf', contentType: 'application/pdf', size: 4,
    sha256: '9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08' })
  expect(sent[0].key).toBeTruthy()
})

test('S5-9 a failed upload says so and leaves it removable', async ({ page }) => {
  await stub(page, { uploadFails: true })
  await open(page, '/journals/j1')
  await page.getByLabel('Add a document').setInputFiles(pdf)
  await expect(page.getByText('receipt.pdf was not uploaded.')).toBeVisible()
  await expect(page.getByText('Not uploaded', { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Remove receipt.pdf' })).toBeVisible()
})

for (const scheme of ['light', 'dark'] as const)
  test(`S5-10 stage 5 screens, ${scheme}: no serious accessibility findings, no sideways scroll`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: scheme })
    await stub(page)
    await open(page, '/')
    const screens = [['overview', '/', 'Overview'], ['periods', '/periods', 'Periods'], ['trial', '/reports/trial-balance', 'Reports'],
      ['ledger', '/reports/general-ledger?account=a1&from=2026-12-01&to=2026-12-31', 'Reports'], ['books', '/reports/books', 'Reports']]
    for (const [name, path, heading] of screens)
      for (const width of [1440, 768, 375]) {
        await page.setViewportSize({ width, height: 900 })
        await page.evaluate((to) => { history.pushState(null, '', to); dispatchEvent(new PopStateEvent('popstate')) }, path)
        await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible()
        await expect(page.getByText(/^Loading/)).toHaveCount(0)
        await expect(page.locator('main')).toHaveCSS('opacity', '1') // a screen still fading in reads as low contrast
        const found = (await new AxeBuilder({ page }).exclude('[data-live-announcer]').analyze())
          .violations.filter((v) => v.impact === 'serious' || v.impact === 'critical')
        expect(found.map((v) => `${v.id}: ${v.nodes.map((n) => n.target).join(' ')}`), `${name} ${width}`).toEqual([])
        expect(await page.evaluate(() => document.documentElement.scrollWidth), `${name} ${width}`).toBeLessThanOrEqual(width)
        await page.screenshot({ path: `test-results/shots/s5-${name}-${scheme}-${width}.png` })
      }
  })

test('S5-11 removing a document with unsaved edits saves them first', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/journals/j1')
  await page.getByLabel('Add a document').setInputFiles(pdf)
  await expect(page.getByText('Document attached')).toBeVisible()
  sent.length = 0
  await page.getByRole('textbox', { name: 'Description' }).fill('Office rent, December')
  await page.getByRole('button', { name: 'Remove receipt.pdf' }).click()
  await page.getByRole('button', { name: 'Remove document' }).click()
  await expect(page.getByText('Document removed')).toBeVisible()
  expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual(['PUT /journals/j1', 'DELETE /attachments/f1'])
})

test('S5-12 a document refused on a new journal leaves you on the saved draft', async ({ page }) => {
  await stub(page)
  await page.route('**/journals/j1/attachments', (r) => r.fulfill({ status: 400, json: { detail: 'That file is too large.' } }))
  await open(page, '/journals/new')
  await page.getByLabel('Add a document').setInputFiles(pdf)
  await expect(page.getByText('That file is too large.')).toBeVisible()
  await expect(page).toHaveURL(/\/journals\/j1$/)
})

for (const [pointer, min] of [['mouse', 24], ['touch', 44]] as const)
  test.describe(`${pointer}`, () => {
    test.use(pointer === 'touch' ? { hasTouch: true, isMobile: true, viewport: { width: 768, height: 1000 } } : { viewport: { width: 1280, height: 900 } })
    test(`S6-5 targets are at least ${min}px with ${pointer}`, async ({ page }) => {
      await stub(page)
      await open(page, '/')
      await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
      const small: string[] = []
      for (const path of ['/', '/periods', '/reports/trial-balance', '/reports/general-ledger?account=a1&from=2026-12-01&to=2026-12-31', '/reports/books', '/reports/verify', '/journals/j1']) {
        await page.evaluate((to) => { history.pushState(null, '', to); dispatchEvent(new PopStateEvent('popstate')) }, path)
        await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
        await expect(page.getByText(/^Loading/)).toHaveCount(0)
        small.push(...(await smallTargets(page, min)).map((s) => `${path}: ${s}`))
        expect(await page.evaluate(() => document.documentElement.scrollWidth), path).toBeLessThanOrEqual(page.viewportSize()!.width)
      }
      expect([...new Set(small)]).toEqual([])
    })
  })

test('S6-9 each period button says which period it acts on', async ({ page }) => {
  await stub(page)
  await open(page, '/periods')
  await expect(page.getByRole('button', { name: 'Close 1 Dec 2026 to 31 Dec 2026' })).toBeVisible()
})

test('S5-sort a column header sorts ascending, descending, then back to normal', async ({ page }) => {
  await stub(page)
  await open(page, '/accounts')
  const table = page.getByRole('region', { name: 'Chart of accounts' })
  const header = table.getByRole('columnheader', { name: 'Name' })
  const first = table.getByRole('row').nth(1)
  await expect(first).toContainText('Cash')
  for (const [state, name] of [['ascending', 'Cash'], ['descending', 'Sales'], [null, 'Cash']] as const) {
    await header.getByRole('button').click()
    if (state) await expect(header).toHaveAttribute('aria-sort', state)
    else await expect(header).not.toHaveAttribute('aria-sort')
    await expect(first).toContainText(name)
  }
  await expect(table.getByRole('columnheader', { name: 'Action' }).getByRole('button')).toHaveCount(0)
})

test('S5-chips a chip narrows the list, and All brings it back', async ({ page }) => {
  await stub(page)
  await open(page, '/accounts')
  const status = page.getByRole('group', { name: 'Status' })
  const rows = page.getByRole('region', { name: 'Chart of accounts' }).locator('tbody tr')
  await expect(rows).toHaveCount(2)
  await status.getByRole('button', { name: /^Inactive/ }).click()
  await expect(rows).toHaveCount(0)
  await expect(page.getByText('No account matches.')).toBeVisible()
  await status.getByRole('button', { name: /^All/ }).click()
  await expect(rows).toHaveCount(2)

  await page.getByRole('link', { name: 'Reports' }).click()
  await page.getByRole('group', { name: 'Account type' }).getByRole('button', { name: /^Assets/ }).click()
  await expect(page.getByRole('row', { name: /4000 Sales/ })).toHaveCount(0)
  // the grand total belongs to the whole ledger, so it is not shown against a part of it
  await expect(page.getByRole('row', { name: /^Total 0/ })).toHaveCount(0)
  await expect(page.getByRole('row', { name: /^Total assets/ })).toBeVisible()
})
