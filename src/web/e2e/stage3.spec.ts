import AxeBuilder from '@axe-core/playwright'
import { expect, type Page, test } from '@playwright/test'
import { smallTargets } from './targets'

// The identity project and the API are stood in; the app and its libraries are real.
const project = 'https://stub.supabase.co'
const jwt = (aal: string) => ['{"alg":"HS256"}', JSON.stringify({ sub: 'u1', aal, amr: [], exp: 4102444800 }), 'sig']
  .map((p) => Buffer.from(p).toString('base64url')).join('.')

type Sent = { method: string; path: string; body: string; key?: string }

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

test('S3-6 a protected action asks for the code in place, keeps what was typed and then saves', async ({ page }) => {
  const sent = await stub(page, { stale: true })
  await open(page, '/settings/company')
  await page.getByRole('button', { name: 'New company' }).click()
  await page.getByLabel('Legal name').fill('Second Company')
  await page.getByRole('button', { name: 'Create company' }).click()
  const dialog = page.getByRole('dialog', { name: 'Enter your code again' })
  await dialog.getByLabel('6-digit code').fill('123456')
  await dialog.getByRole('button', { name: 'Confirm' }).click()
  await expect(page.getByText('Company created')).toBeVisible()
  expect(sent).toHaveLength(2)
  expect(sent[1].body).toBe(sent[0].body)
  expect(sent[1].key).toBe(sent[0].key)
  expect(sent[0].key).toBeTruthy()
})

test('S3-7 cancelling the code saves nothing and leaves the form', async ({ page }) => {
  const sent = await stub(page, { stale: true })
  await open(page, '/settings/company')
  await page.getByRole('button', { name: 'New company' }).click()
  await page.getByLabel('Legal name').fill('Second Company')
  await page.getByRole('button', { name: 'Create company' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click()
  await expect(page.getByLabel('Legal name')).toHaveValue('Second Company')
  await expect(page.getByRole('alert').filter({ hasText: 'second factor' })).toBeVisible()
  expect(sent).toHaveLength(1)
})

test('S3-8 editing an account keeps its parent and description; a refusal is shown in the panel', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/accounts')
  await page.getByRole('button', { name: 'Edit 1010 Petty cash' }).click()
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByText('Account saved')).toBeVisible()
  expect(JSON.parse(sent[0].body)).toEqual({ name: 'Petty cash', parentId: 'a1', description: 'Kept', isActive: true })
  await page.getByRole('button', { name: 'New account' }).click()
  await page.getByLabel('Code', { exact: true }).fill('1000')
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Again')
  await page.getByRole('button', { name: 'Add account' }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'conflicts' })).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.getByRole('button', { name: 'New account' })).toBeFocused()
})

test('S3-9 an import is checked before it is saved, and bad lines are listed', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/accounts')
  const file = (text: string) => ({ name: 'chart.csv', mimeType: 'text/csv', buffer: Buffer.from(text) })
  await page.getByRole('button', { name: 'Import CSV' }).click()
  await page.getByLabel('CSV file').setInputFiles(file('bad'))
  await page.getByRole('button', { name: 'Check the file' }).click()
  await expect(page.getByText('Line 2: Unknown account type.')).toBeVisible()
  await page.getByLabel('CSV file').setInputFiles(file('code,name,type,parent_code,contra'))
  await page.getByRole('button', { name: 'Check the file' }).click()
  await expect(page.getByText('Nothing is saved yet')).toBeVisible()
  await page.getByRole('button', { name: 'Import 2 accounts' }).click()
  await expect(page.getByText('Imported 2 accounts')).toBeVisible()
  expect(sent.map((s) => s.path.split('?')[1])).toEqual(['dryRun=true', 'dryRun=true', 'dryRun=false'])
  expect(sent[2].body).toBe('code,name,type,parent_code,contra')
})

test('S3-10 users are added by ID, and roles are saved as they are ticked', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/settings/users')
  await page.getByRole('button', { name: 'Add user' }).click()
  await page.getByLabel('User ID').fill('someone@example.test')
  await page.getByLabel('Email').fill('cy@example.test')
  await page.getByRole('button', { name: 'Save user' }).click()
  expect(sent).toHaveLength(0)
  await page.getByRole('link', { name: 'Roles' }).click()
  await page.getByRole('checkbox', { name: 'Approver: ben@example.test' }).click()
  await expect(page.getByText('Role given')).toBeVisible()
  await page.getByRole('checkbox', { name: 'Preparer: ben@example.test' }).click()
  await expect(page.getByText('Role removed')).toBeVisible()
  expect(sent.map((s) => `${s.method} ${s.path}`)).toEqual(['PUT /api/entities/e1/members/m2/approver', 'DELETE /api/entities/e1/members/m2/preparer'])
})

const screens = [
  ['company', '/settings/company', 'New company'], ['users', '/settings/users', 'Add user'], ['roles', '/settings/roles', null],
  ['accounts', '/accounts', 'New account'], ['periods', '/periods', 'New fiscal year'],
] as const

for (const scheme of ['light', 'dark'] as const) {
  test(`S3-11 setup screens, ${scheme}: no serious accessibility findings, no sideways scroll`, async ({ page }) => {
    test.setTimeout(90_000)
    await page.emulateMedia({ colorScheme: scheme })
    await stub(page)
    await open(page, '/accounts')
    for (const [name, path, add] of screens) {
      for (const width of [1440, 768, 375]) {
        await page.setViewportSize({ width, height: 900 })
        await page.evaluate((to) => { history.pushState(null, '', to); dispatchEvent(new PopStateEvent('popstate')) }, path)
        await expect(page.getByRole('table').first()).toBeVisible()
        if (add) await page.getByRole('button', { name: add }).first().click()
        // a screen and a pane fade in: text read half way through looks low in contrast
        await expect(page.locator('[data-pane][style*="opacity"], main[style*="opacity"]')).toHaveCount(0)
        const found = (await new AxeBuilder({ page }).exclude('[data-live-announcer]').analyze())
          .violations.filter((v) => v.impact === 'serious' || v.impact === 'critical')
        expect(found.map((v) => `${v.id}: ${v.nodes.map((n) => n.target).join(' ')}`), `${name} ${width}`).toEqual([])
        expect(await page.evaluate(() => document.documentElement.scrollWidth), `${name} ${width}`).toBeLessThanOrEqual(width)
        await page.screenshot({ path: `test-results/shots/${name}-${scheme}-${width}.png` })
        if (add) await page.getByRole('button', { name: 'Cancel' }).click()
        await expect(page.locator('[data-pane]')).toHaveCount(0)
      }
    }
  })
}

for (const [pointer, min] of [['mouse', 24], ['touch', 44]] as const)
  test.describe(`${pointer}`, () => {
    test.use(pointer === 'touch' ? { hasTouch: true, isMobile: true, viewport: { width: 768, height: 1000 } } : { viewport: { width: 1280, height: 900 } })
    test(`S3-20 targets on sign-in and the setup screens are at least ${min}px with ${pointer}`, async ({ page }) => {
      await stub(page)
      await page.goto('/sign-in')
      await expect(page.getByLabel('Email')).toBeVisible()
      const small = (await smallTargets(page, min)).map((s) => `sign-in: ${s}`)
      await open(page, '/accounts')
      for (const [name, path, add] of screens) {
        await page.evaluate((to) => { history.pushState(null, '', to); dispatchEvent(new PopStateEvent('popstate')) }, path)
        await expect(page.getByRole('table').first()).toBeVisible()
        small.push(...(await smallTargets(page, min)).map((s) => `${name}: ${s}`))
        if (!add) continue
        await page.getByRole('button', { name: add }).first().click()
        await expect(page.locator('[data-pane][style*="opacity"]')).toHaveCount(0)
        small.push(...(await smallTargets(page, min)).map((s) => `${name} form: ${s}`))
        await page.getByRole('button', { name: 'Cancel' }).click()
        await expect(page.locator('[data-pane]')).toHaveCount(0)
      }
      expect([...new Set(small)]).toEqual([])
    })
  })

// Records every transform the app writes, to see what moved.
const watch = (page: Page) => page.addInitScript(() => {
  const moved = new Set<string>()
  Object.assign(window, { moved })
  new MutationObserver((all) => all.forEach((m) => {
    const el = m.target as HTMLElement
    if (/translate|scale\(0/.test(el.getAttribute?.('style') ?? '')) moved.add(el.tagName)
  })).observe(document, { subtree: true, attributes: true, attributeFilter: ['style'] })
})
const moved = (page: Page) => page.evaluate(() => [...(window as unknown as { moved: Set<string> }).moved])

for (const motion of ['no-preference', 'reduce'] as const) {
  test(`S3-12 the panel opens and closes ${motion === 'reduce' ? 'without movement when less motion is asked for' : 'with movement and settles cleanly'}`, async ({ page }) => {
    await page.emulateMedia({ reducedMotion: motion })
    await watch(page)
    await stub(page)
    await open(page, '/accounts')
    await page.getByRole('button', { name: 'New account' }).click()
    const panel = page.getByRole('complementary', { name: 'New account' })
    await expect(panel).not.toHaveAttribute('style', /transform|opacity/)
    if (motion === 'reduce') expect(await moved(page)).not.toContain('ASIDE')
    else expect(await moved(page)).toContain('ASIDE')
    await panel.getByRole('button', { name: 'Cancel' }).click()
    await expect(panel).toBeHidden()
  })
}

test('S3-13 company settings save with no TIN or address', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/settings/company')
  await page.getByRole('button', { name: 'Edit Example Trading Company' }).click()
  await page.getByLabel('A second person must post each entry').check()
  await page.getByRole('button', { name: 'Save changes' }).click()
  await expect(page.getByText('Company saved')).toBeVisible()
  // blank means none: the server clears what was there
  expect(JSON.parse(sent[0].body)).toMatchObject({ registeredAddress: '', tin: '', makerChecker: true })
})

test('S3-14 trying again recovers after the companies could not be loaded', async ({ page }) => {
  await stub(page)
  let failed = false
  await page.route('**/api/entities', (route) => {
    if (failed) return route.fallback()
    failed = true
    return route.abort()
  })
  await open(page, '/settings/company')
  await page.getByRole('button', { name: 'Try again' }).click()
  await expect(page.getByRole('cell', { name: 'Example Trading Company', exact: true })).toBeVisible()
  await expect(page.getByRole('banner').getByText('Example Trading Company')).toBeVisible()
})

test('S3-15 a role or user change that never arrives is reported and can be tried again', async ({ page }) => {
  await stub(page)
  await page.route('**/api/**', (route) => route.request().method() === 'GET' ? route.fallback() : route.abort())
  await open(page, '/settings/roles')
  const approver = page.getByRole('checkbox', { name: 'Approver: ben@example.test' })
  await approver.click()
  await expect(page.getByRole('alert').filter({ hasText: 'not saved' })).toBeVisible()
  await expect(approver).toBeEnabled()
  await page.getByRole('link', { name: 'Users' }).click()
  await page.getByRole('button', { name: 'Disable ben@example.test' }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'not saved' })).toBeVisible()
})

test('S3-16 on a narrow screen nothing behind the pane can be reached', async ({ page }) => {
  await stub(page)
  await open(page, '/settings/users')
  await page.setViewportSize({ width: 375, height: 800 })
  await page.getByRole('button', { name: 'Add user' }).click()
  const reachable = () => page.evaluate(() => [...document.querySelectorAll<HTMLElement>('#root :is(a[href], button, input, select, [tabindex="0"])')]
    .filter((el) => !el.closest('[inert], [data-pane]')).map((el) => el.textContent || el.getAttribute('aria-label')))
  expect(await reachable()).toEqual([])
  await page.getByRole('button', { name: 'Cancel' }).click()
  await expect(page.locator('[inert]')).toHaveCount(0)
})

const twoCompanies = (page: Page) => page.route('**/api/entities', (route) => route.request().method() !== 'GET' ? route.fallback() : route.fulfill({
  json: [['e1', 'Example Trading Company'], ['e2', 'Second Company']].map(([id, legalName]) => ({ id, legalName, functionalCurrency: 'PHP', makerChecker: false })),
}))

test('S3-17 switching company closes the open form, so it cannot save into the other one', async ({ page }) => {
  await stub(page)
  await twoCompanies(page)
  await open(page, '/accounts')
  await page.getByRole('button', { name: 'Import CSV' }).click()
  await page.getByLabel('CSV file').setInputFiles({ name: 'c.csv', mimeType: 'text/csv', buffer: Buffer.from('code') })
  await page.getByRole('button', { name: 'Check the file' }).click()
  await expect(page.getByText('Nothing is saved yet')).toBeVisible()
  await page.getByRole('combobox', { name: 'Company' }).selectOption('e2')
  await expect(page.locator('[data-pane]')).toHaveCount(0)
  await page.getByRole('link', { name: 'Periods' }).click()
  await page.getByRole('button', { name: 'New fiscal year' }).click()
  await page.getByRole('combobox', { name: 'Company' }).selectOption('e1')
  await expect(page.locator('[data-pane]')).toHaveCount(0)
})

test('S3-18 signing out while the code is being asked does not leave later actions waiting', async ({ page }) => {
  await stub(page)
  await page.route('**/api/entities', (route) => route.request().method() === 'GET' ? route.fallback()
    : route.fulfill({ status: 403, json: { title: 'mfa_required' } }))
  await open(page, '/settings/company')
  const create = async () => {
    await page.getByRole('button', { name: 'New company' }).click()
    await page.getByLabel('Legal name').fill('Second Company')
    await page.getByRole('button', { name: 'Create company' }).click()
    await expect(page.getByRole('dialog', { name: 'Enter your code again' })).toBeVisible()
  }
  await create()
  // as another tab signing out would
  await page.evaluate(() => {
    localStorage.removeItem('sb-stub-auth-token')
    new BroadcastChannel('sb-stub-auth-token').postMessage({ event: 'SIGNED_OUT', session: null })
  })
  await page.getByLabel('Email').fill('ana@example.test')
  await page.getByLabel('Password').fill('right')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByLabel('6-digit code').fill('123456')
  await page.getByRole('button', { name: 'Verify' }).click()
  await create()
})

test('S3-19 a CSV file that is not UTF-8 is refused before anything is sent', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/accounts')
  await page.getByRole('button', { name: 'Import CSV' }).click()
  // "Pe\u00f1a" as Excel's plain CSV writes it
  await page.getByLabel('CSV file').setInputFiles({ name: 'c.csv', mimeType: 'text/csv', buffer: Buffer.from([0x50, 0x65, 0xf1, 0x61]) })
  await page.getByRole('button', { name: 'Check the file' }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'CSV UTF-8' })).toBeVisible()
  expect(sent).toHaveLength(0)
})

test('S3-20 companies that could not be loaded are not reported as no company', async ({ page }) => {
  await stub(page)
  await page.route('**/api/entities', (route) => route.abort())
  await open(page, '/accounts')
  for (const name of ['Accounts', 'Periods', 'Settings']) {
    await page.getByRole('link', { name }).click()
    await expect(page.getByRole('main').getByRole('button', { name: 'Try again' })).toBeVisible()
    await expect(page.getByRole('main')).not.toContainText(/Add a company|No company yet/)
  }
  await page.getByRole('link', { name: 'Roles' }).click()
  await expect(page.getByRole('main').getByRole('button', { name: 'Try again' })).toBeVisible()
  await expect(page.getByRole('main')).not.toContainText('Add a company')
})

test('S3-21 another login taking over the browser replaces the one shown', async ({ page }) => {
  await stub(page)
  await open(page, '/accounts')
  await expect(page.getByText('ana@example.test')).toBeVisible()
  await page.evaluate(() => {
    const session = JSON.parse(localStorage.getItem('sb-stub-auth-token')!)
    session.user = { ...session.user, id: 'u2', email: 'ben@example.test' }
    localStorage.setItem('sb-stub-auth-token', JSON.stringify(session))
    new BroadcastChannel('sb-stub-auth-token').postMessage({ event: 'SIGNED_IN', session })
  })
  await expect(page.getByText('ben@example.test')).toBeVisible()
})

test('S3-22 a user ID is saved in lower case, as the sign-in gives it', async ({ page }) => {
  const sent = await stub(page)
  await open(page, '/settings/users')
  await page.getByRole('button', { name: 'Add user' }).click()
  await page.getByLabel('User ID').fill('71804D4B-9D6B-414A-BEF5-8E1A5ACF0690')
  await page.getByLabel('Email').fill('cy@example.test')
  await page.getByRole('button', { name: 'Save user' }).click()
  await expect(page.getByText('User added')).toBeVisible()
  expect(JSON.parse(sent[0].body).subject).toBe('71804d4b-9d6b-414a-bef5-8e1a5acf0690')
})

test('S3-23 the pane stays open while it is saving, so a refusal is seen', async ({ page }) => {
  await stub(page)
  let answer = () => {}
  const held = new Promise<void>((resolve) => { answer = resolve })
  await page.route('**/api/entities/e1/accounts', async (route) => {
    if (route.request().method() === 'GET') return route.fallback()
    await held
    return route.fulfill({ status: 409, json: { detail: 'The change conflicts with existing data or rules.' } })
  })
  await open(page, '/accounts')
  await page.getByRole('button', { name: 'New account' }).click()
  await page.getByLabel('Code', { exact: true }).fill('1000')
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill('Again')
  await page.getByRole('button', { name: 'Add account' }).click()
  await expect(page.getByRole('button', { name: 'Cancel' })).toBeDisabled()
  await page.keyboard.press('Escape')
  answer()
  await expect(page.getByRole('alert').filter({ hasText: 'conflicts' })).toBeVisible()
})

test('S3-24 a list that fails to refresh stays on screen, with a way to try again', async ({ page }) => {
  await stub(page)
  let reads = 0
  await page.route('**/api/entities/e1/members', (route) => ++reads > 1 ? route.abort() : route.fallback())
  await open(page, '/settings/roles')
  await page.getByRole('checkbox', { name: 'Approver: ben@example.test' }).click()
  await expect(page.getByRole('alert').filter({ hasText: 'could not be loaded' })).toBeVisible()
  await expect(page.getByRole('table', { name: 'Roles' }).or(page.getByRole('region', { name: 'Roles' })).first()).toBeVisible()
})
