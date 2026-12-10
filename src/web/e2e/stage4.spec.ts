import AxeBuilder from '@axe-core/playwright'
import { expect, type Page, test } from '@playwright/test'
import { smallTargets } from './targets'

// The identity project and the API are stood in; the app and its libraries are real.
const project = 'https://stub.supabase.co'
const jwt = ['{"alg":"HS256"}', JSON.stringify({ sub: 'u1', aal: 'aal2', amr: [], exp: 4102444800 }), 'sig']
  .map((p) => Buffer.from(p).toString('base64url')).join('.')

type World = { roles?: string[]; status?: 'draft' | 'posted'; faults?: { code: string; message: string }[] }
type Sent = { method: string; path: string; body: string; key?: string }

async function stub(page: Page, { roles = ['preparer', 'approver'], status = 'draft', faults = [] }: World = {}) {
  const sent: Sent[] = []
  let state = status
  const user = { id: 'u1', aud: 'authenticated', email: 'ana@example.test', factors: [{ id: 'f1', factor_type: 'totp', status: 'verified' }] }
  const session = { access_token: jwt, refresh_token: 'r', token_type: 'bearer', expires_in: 3600, expires_at: 4102444800, user }
  const account = (id: string, code: string, name: string) => ({ id, code, name, accountType: 'asset', normalBalance: 'debit', isContra: false, parentId: null, isActive: true })
  const line = (lineNo: number, accountId: string, debit: number, credit: number) =>
    ({ lineNo, accountId, currency: 'PHP', debit, credit, rate: 1, funcDebit: debit, funcCredit: credit, isRounding: false })
  const journal = () => ({
    id: 'j1', status: state, version: 3, accountingDate: '2026-12-09', description: 'Office rent', journalNumber: state === 'posted' ? 14 : null,
    reversesJournalId: null, correctsJournalId: null, lines: [line(1, 'a1', 500, 0), line(2, 'a2', 0, 500)], references: [], attachments: [],
  })
  await page.route('**/config.json', (r) => r.fulfill({ json: { supabaseUrl: project, publishableKey: 'sb_publishable_stub' } }))
  await page.route(`${project}/auth/v1/**`, (route) => route.fulfill({ json: route.request().url().includes('/user') ? user : session }))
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
      if (path.startsWith('/journals/j1/post')) state = 'posted'
      if (path.startsWith('/journals/j1/correct')) return reply({ reversalId: 'r1', draftId: 'j2' })
      if (path.startsWith('/journals/j1/reverse')) return reply({ result: 'r1' })
      return reply({ id: 'j1', result: 14 })
    }
    if (path === '/periods') return reply([{ id: 'p1', fiscalYear: 2026, startDate: '2026-12-01', endDate: '2026-12-31', status: 'open' }])
    if (path === '/accounts') return reply([account('a1', '1000', 'Cash'), account('a2', '4000', 'Sales')])
    if (path.endsWith('/preflight')) return reply({ faults })
    if (path.startsWith('/journals?')) return reply({ total: 1, page: 1, pageSize: 100, journals: [
      { id: 'j1', status: state, accountingDate: '2026-12-09', journalNumber: null, description: 'Office rent', amount: 500, reversed: false, createdByEmail: 'ana@example.test' }] })
    if (path.startsWith('/journals/')) return reply(journal())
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

const field = (page: Page, name: string) => page.getByRole('textbox', { name, exact: true }).or(page.getByRole('combobox', { name, exact: true }))

test('S4-10 a journal is entered and saved without a mouse; only Enter adds a line', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/journals/new')
  await field(page, 'Date').fill('10 Dec 2026')
  await field(page, 'Description').fill('Cash sale')
  await field(page, 'Account, line 1').pressSequentially('100')
  await page.keyboard.press('Tab')
  await expect(field(page, 'Account, line 1')).toHaveValue('1000 Cash')
  await page.keyboard.type('45000')
  await page.keyboard.press('Tab')
  await expect(field(page, 'Credit, line 1')).toBeFocused()
  await expect(field(page, 'Debit, line 1')).toHaveValue('45,000.00')
  await expect(page.getByRole('status', { name: 'Totals' })).toContainText('Difference 45,000.00')
  await page.keyboard.press('Enter')
  await expect(field(page, 'Account, line 2')).toBeFocused()
  await page.getByRole('button', { name: 'Remove line 2' }).click()
  await field(page, 'Account, line 2').fill('sales')
  await page.keyboard.press('Enter')
  await field(page, 'Credit, line 2').fill('45,000')
  // Tab out of the last line adds nothing
  await field(page, 'Credit, line 2').press('Tab')
  await page.keyboard.press('Tab')
  await expect(field(page, 'Account, line 3')).toHaveCount(0)
  await page.getByRole('button', { name: 'Save draft' }).click()
  await expect(page.getByText('Draft saved')).toBeVisible()
  const body = JSON.parse(sent[0].body)
  expect(sent[0].key).toBeTruthy()
  expect(body).toMatchObject({ accountingDate: '2026-12-10', description: 'Cash sale' })
  expect(body.lines.map((l: { accountId: string; debit: number; credit: number }) => [l.accountId, l.debit, l.credit])).toEqual([['a1', 45000, 0], ['a2', 0, 45000]])
})

test('S4-11 pasted rows fill the lines and bad ones are marked before saving', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/journals/new')
  await field(page, 'Account, line 1').evaluate((el) => {
    const data = new DataTransfer()
    data.setData('text/plain', '1000\tCash\t100.00\t\n9999\tNone\t\t100.00\n')
    el.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }))
  })
  await expect(field(page, 'Account, line 1')).toHaveValue('1000 Cash')
  await expect(page.getByText('No account has the code 9999.')).toBeVisible()
  await page.getByRole('button', { name: 'Save draft' }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'marked lines' })).toBeVisible()
  expect(sent).toHaveLength(0)
})

test('S4-12 work not saved to the server is kept in the browser and offered back', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/journals/new')
  await field(page, 'Description').fill('Half typed')
  await page.getByRole('link', { name: 'Journals', exact: true }).click()
  await page.getByRole('link', { name: 'New journal' }).click()
  await expect(page.getByText('Not saved to the server')).toBeVisible()
  await page.getByRole('button', { name: 'Restore' }).click()
  await expect(field(page, 'Description')).toHaveValue('Half typed')
  expect(sent).toHaveLength(0)
})

test('S4-13 posting saves nothing extra, confirms the company and posts the version read', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/journals/j1')
  await page.getByRole('button', { name: 'Post', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: 'Post this journal?' })
  await expect(dialog).toContainText('Example Trading Company')
  await dialog.getByRole('button', { name: 'Post journal' }).click()
  await expect(page.getByRole('heading', { name: 'Journal GJ-14' })).toBeVisible()
  expect(sent.map((s) => s.path)).toEqual(['/journals/j1/post?version=3'])
  await expect(page.getByRole('textbox')).toHaveCount(0)
})

test('S4-14 faults found by the check are listed and nothing is posted', async ({ page }) => {
  const sent = await stub(page, { faults: [{ code: 'parent_account', message: 'Account 1000 has child accounts.' }] })
  await open(page, '/journals/j1')
  await page.getByRole('button', { name: 'Post', exact: true }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'child accounts' })).toBeVisible()
  await expect(page.getByRole('row').filter({ has: page.getByRole('combobox', { name: 'Account, line 1' }) })).toContainText('has child accounts')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(sent).toHaveLength(0)
})

test('S4-15 reversing and correcting ask first and use the date given', async ({ page }) => {
  const sent = await stub(page, { status: 'posted' })
  await open(page, '/journals/j1')
  await page.getByRole('button', { name: 'Correct' }).click()
  const dialog = page.getByRole('dialog', { name: 'Correct this journal?' })
  await dialog.getByRole('textbox', { name: 'Date of the reversal' }).fill('12/11/2026')
  await dialog.getByRole('button', { name: 'Reverse and open a new draft' }).click()
  await expect(page).toHaveURL(/\/journals\/j2$/)
  expect(sent[0].path).toBe('/journals/j1/correct?date=2026-12-11')
  expect(sent[0].key).toBeTruthy()
})

test('S4-16 a viewer reads and is offered no actions', async ({ page }) => {
  await stub(page, { roles: ['viewer'] })
  await open(page, '/journals')
  await expect(page.getByRole('link', { name: 'Office rent' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'New journal' })).toHaveCount(0)
  await page.getByRole('link', { name: 'Office rent' }).click()
  await expect(page.getByRole('heading', { name: 'Draft journal' })).toBeVisible()
  await expect(page.getByRole('button', { name: /Post|Save|Discard/ })).toHaveCount(0)
})

test('S4-17 the totals bar sits where the person chose, and the choice is kept', async ({ page }) => {
  await stub(page)
  await open(page, '/settings')
  await page.getByRole('radio', { name: 'At the top' }).check()
  await page.getByRole('link', { name: 'Journals', exact: true }).click()
  await page.getByRole('link', { name: 'New journal' }).click()
  const bar = page.getByRole('status', { name: 'Totals' })
  const above = async () => (await bar.boundingBox())!.y < (await field(page, 'Date').boundingBox())!.y
  expect(await above()).toBe(true)
  await page.getByRole('link', { name: 'Settings' }).click()
  await page.getByRole('radio', { name: 'At the bottom' }).check()
  await page.getByRole('link', { name: 'Journals', exact: true }).click()
  await page.getByRole('link', { name: 'New journal' }).click()
  expect(await above()).toBe(false)
})

for (const scheme of ['light', 'dark'] as const)
  test(`S4-18 journal screens, ${scheme}: no serious accessibility findings, no sideways scroll`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: scheme })
    await stub(page)
    await open(page, '/journals')
    for (const [name, path] of [['list', '/journals'], ['entry', '/journals/j1']] as const) {
      for (const width of [1440, 768, 375]) {
        await page.setViewportSize({ width, height: 900 })
        await page.evaluate((to) => { history.pushState(null, '', to); dispatchEvent(new PopStateEvent('popstate')) }, path)
        await expect(page.getByRole('table')).toBeVisible()
        await expect(page.locator('main')).toHaveCSS('opacity', '1') // a screen still fading in reads as low contrast
        const found = (await new AxeBuilder({ page }).exclude('[data-live-announcer]').analyze())
          .violations.filter((v) => v.impact === 'serious' || v.impact === 'critical')
        expect(found.map((v) => `${v.id}: ${v.nodes.map((n) => n.target).join(' ')}`), `${name} ${width}`).toEqual([])
        expect(await page.evaluate(() => document.documentElement.scrollWidth), `${name} ${width}`).toBeLessThanOrEqual(width)
        await page.screenshot({ path: `test-results/shots/journal-${name}-${scheme}-${width}.png` })
      }
    }
  })

test('S4-19 faults stay on screen when Check saves the draft first', async ({ page }) => {
  const sent = await stub(page, { faults: [{ code: 'parent_account', message: 'Account 1000 has child accounts.' }] })
  await open(page, '/journals/j1')
  await field(page, 'Description').fill('Office rent, December')
  await page.getByRole('button', { name: 'Check' }).click()
  await expect(page.getByText('Draft saved')).toBeVisible()
  await page.waitForTimeout(500)
  await expect(page.getByRole('alert').filter({ hasText: 'child accounts' })).toBeVisible()
  expect(sent.map((s) => s.method)).toEqual(['PUT'])
})

for (const [pointer, min] of [['mouse', 24], ['touch', 44]] as const)
  test.describe(`${pointer}`, () => {
    test.use(pointer === 'touch' ? { hasTouch: true, isMobile: true, viewport: { width: 768, height: 1000 } } : { viewport: { width: 1280, height: 900 } })
    test(`S6-4 targets are at least ${min}px with ${pointer}`, async ({ page }) => {
      await stub(page)
      await open(page, '/')
      await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
      const small: string[] = []
      for (const path of ['/journals', '/journals/j1', '/journals/new', '/settings/preferences']) {
        await page.evaluate((to) => { history.pushState(null, '', to); dispatchEvent(new PopStateEvent('popstate')) }, path)
        await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
        await expect(page.getByText(/^Loading/)).toHaveCount(0)
        small.push(...(await smallTargets(page, min)).map((s) => `${path}: ${s}`))
        expect(await page.evaluate(() => document.documentElement.scrollWidth), path).toBeLessThanOrEqual(page.viewportSize()!.width)
      }
      expect([...new Set(small)]).toEqual([])
    })
  })

test('S6-6 a warning carries a triangle and success a check, in the theme colours', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'dark' })
  await stub(page)
  await open(page, '/journals/new')
  await field(page, 'Debit, line 1').fill('5')
  await expect(page.getByRole('status', { name: 'Totals' }).locator('svg')).toHaveCount(1)
  await field(page, 'Debit, line 1').fill('')
  await field(page, 'Description').fill('Half typed')
  await page.getByRole('link', { name: 'Journals', exact: true }).click()
  await page.getByRole('link', { name: 'New journal' }).click()
  await expect(page.getByText('Not saved to the server').locator('xpath=ancestor::div[1]').locator('svg')).toHaveCount(1)
})

test('S6-7 saving says so with a check on a dark surface', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'dark' })
  await stub(page)
  await open(page, '/journals/j1')
  await field(page, 'Description').fill('Office rent, December')
  await page.getByRole('button', { name: 'Save draft' }).click()
  const notice = page.locator('[data-sonner-toast][data-type=success]')
  await expect(notice.locator('svg')).toBeVisible()
  await expect(notice).toHaveCSS('background-color', 'rgb(24, 33, 30)')
})

test('S6-8 a filter date that cannot be read says so', async ({ page }) => {
  await stub(page)
  await open(page, '/journals')
  await page.getByRole('textbox', { name: 'From date' }).fill('31/12/2026')
  await page.getByRole('textbox', { name: 'To date' }).click()
  await expect(page.getByText('Give the date like 10 Dec 2026.')).toBeVisible()
})

test('S7-1 the drafts count is read again after a posting that stays on the same page', async ({ page }) => {
  await stub(page)
  await open(page, '/journals/j1')
  let reads = 0
  page.on('request', (r) => { if (r.url().includes('status=draft') && r.url().includes('pageSize=1')) reads++ })
  await page.getByRole('button', { name: 'Post', exact: true }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Post journal' }).click()
  await expect(page.getByRole('heading', { name: 'Journal GJ-14' })).toBeVisible()
  await expect.poll(() => reads).toBeGreaterThan(0)
})
