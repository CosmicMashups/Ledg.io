import AxeBuilder from '@axe-core/playwright'
import { expect, type Page, test } from '@playwright/test'

// The identity project and the API are stood in; the app and its libraries are real.
const project = 'https://stub.supabase.co'
type World = { admin?: boolean; roles?: string[]; factor?: boolean; known?: boolean }

const jwt = (aal: string) => ['{"alg":"HS256"}', JSON.stringify({ sub: 'u1', aal, amr: [], exp: 4102444800 }), 'sig']
  .map((p) => Buffer.from(p).toString('base64url')).join('.')

async function stub(page: Page, { admin = false, roles = ['preparer'], factor = false, known = true }: World = {}) {
  const user = { id: 'u1', aud: 'authenticated', email: 'ana@example.test',
    factors: factor ? [{ id: 'f1', factor_type: 'totp', status: 'verified' }] : [] }
  const session = (aal: string) => ({ access_token: jwt(aal), refresh_token: 'r', token_type: 'bearer', expires_in: 3600, expires_at: 4102444800, user })
  await page.route('**/config.json', (r) => r.fulfill({ json: { supabaseUrl: project, publishableKey: 'sb_publishable_stub' } }))
  await page.route(`${project}/auth/v1/**`, (route) => {
    const path = new URL(route.request().url()).pathname.replace('/auth/v1', '')
    const body = route.request().postDataJSON() ?? {}
    if (path === '/token') return body.password === 'right' ? route.fulfill({ json: session('aal1') })
      : route.fulfill({ status: 400, json: { code: 'invalid_credentials', msg: 'Invalid login credentials' } })
    if (path === '/user') return route.fulfill({ json: user })
    if (path === '/factors') return route.fulfill({ json: { id: 'f2', type: 'totp', totp: { qr_code: '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 2 2"><path d="M0 0h1v1H0zM1 1h1v1H1z"/></svg>', secret: 'SAMPLEKEY', uri: 'otpauth://stub' } } })
    if (path.endsWith('/challenge')) return route.fulfill({ json: { id: 'c1', type: 'totp', expires_at: 4102444800 } })
    if (path.endsWith('/verify')) return body.code === '123456' ? route.fulfill({ json: session('aal2') })
      : route.fulfill({ status: 422, json: { code: 'mfa_verification_failed', msg: 'Invalid code' } })
    return route.fulfill({ json: {} })
  })
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/me') return known ? route.fulfill({ json: { id: 'm1', isAdmin: admin, entities: [{ legalEntityId: 'e1', roles }] } }) : route.fulfill({ status: 403 })
    if (path === '/api/entities') return route.fulfill({ json: [{ id: 'e1', legalName: 'Example Trading Company' }] })
    if (path.endsWith('/accounts')) return route.fulfill({ json: [] })
    if (path.endsWith('/journals')) return route.fulfill({ json: { total: 0, page: 1, pageSize: 5, journals: [] } })
    if (path.endsWith('/trial-balance')) return route.fulfill({ json: { currency: 'PHP', unclosedEarnings: 0, rows: [], totalsByType: {}, totals: { openingBalance: 0, debit: 0, credit: 0, closingBalance: 0 } } })
    return route.fulfill({ json: [{ id: 'p1', fiscalYear: 2026, startDate: '2026-01-01', endDate: '2099-12-31', status: 'open' }] })
  })
}

async function signIn(page: Page, password = 'right') {
  await page.getByLabel('Email').fill('ana@example.test')
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
}

test('S2-10 signing in returns to the page asked for', async ({ page }) => {
  await stub(page)
  await page.goto('/journals?status=draft')
  await expect(page).toHaveURL(/\/sign-in\?next=/)
  await signIn(page)
  await expect(page).toHaveURL(/\/journals\?status=draft$/)
  await expect(page.getByRole('heading', { name: 'Journals' })).toBeVisible()
  await expect(page.getByText('Example Trading Company')).toBeVisible()
  await expect(page.getByText('Open period: 1 Jan 2026 to 31 Dec 2099')).toBeVisible()
  await page.getByRole('link', { name: 'Settings' }).click()
  await expect(page.getByRole('link', { name: 'Preferences' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Users' })).toHaveCount(0)
  await page.goBack()
})

test('S2-11 a wrong password says no more than that', async ({ page }) => {
  await stub(page)
  await page.goto('/')
  await signIn(page, 'wrong')
  await expect(page.getByRole('alert')).toHaveText('The email or password is wrong.')
})

test('S2-12 an approver is asked for a code and keeps the return address', async ({ page }) => {
  await stub(page, { roles: ['approver'], factor: true })
  await page.goto('/periods')
  await signIn(page)
  await page.getByLabel('6-digit code').fill('000000')
  await page.getByRole('button', { name: 'Verify' }).click()
  await expect(page.getByRole('alert')).toHaveText('That code did not work. Enter the newest one from your app.')
  await page.getByLabel('6-digit code').fill('123 456')
  await page.getByRole('button', { name: 'Verify' }).click()
  await expect(page).toHaveURL(/\/periods$/)
})

test('S2-13 an administrator without an authenticator sets one up, then sees Settings', async ({ page }) => {
  await stub(page, { admin: true })
  await page.goto('/')
  await signIn(page)
  await expect(page.getByRole('img', { name: 'QR code for your authenticator app' })).toBeVisible()
  await expect(page.getByText('SAMPLEKEY')).toBeVisible()
  await page.getByLabel('6-digit code').fill('123456')
  await page.getByRole('button', { name: 'Finish setup' }).click()
  await expect(page.getByRole('link', { name: 'Settings' })).toBeVisible()
})

test('S2-14 a login unknown to Ledg.io is told what to give the administrator', async ({ page }) => {
  await stub(page, { known: false })
  await page.goto('/')
  await signIn(page)
  await expect(page.getByRole('heading', { name: 'Your login is not set up in Ledg.io' })).toBeVisible()
  await expect(page.getByText('u1', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: 'Sign out' }).click()
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible()
})

const sizes = [[1440, 900], [1280, 800], [768, 1024], [375, 740]]
for (const theme of ['light', 'dark'] as const)
  test(`S2-15 sign-in and frame, ${theme}: no serious accessibility findings, no sideways scroll`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: theme })
    await stub(page, { admin: true, factor: true })
    const check = async (name: string) => {
      for (const [width, height] of sizes) {
        await page.setViewportSize({ width, height })
        expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${name} ${width}`).toBeLessThanOrEqual(0)
        // React Aria's announcer keeps a message pointing at the button that was just left
        const found = (await new AxeBuilder({ page }).exclude('[data-live-announcer]').analyze()).violations.filter((v) => v.impact === 'serious' || v.impact === 'critical')
        expect(found.map((v) => `${v.id}: ${v.nodes[0].target}`), `${name} ${width}`).toEqual([])
        await page.screenshot({ path: `test-results/shots/${name}-${theme}-${width}.png` })
      }
    }
    await page.goto('/')
    await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible()
    await page.evaluate(() => document.fonts.ready)
    await check('sign-in')
    await signIn(page)
    await page.getByLabel('6-digit code').fill('123456')
    await page.getByRole('button', { name: 'Verify' }).click()
    await expect(page.getByText('Example Trading Company')).toBeVisible()
    await check('frame')
  })

test('S2-16 keyboard only: skip link, then the sidebar, with the current page marked', async ({ page }) => {
  await stub(page)
  await page.goto('/')
  await signIn(page)
  await expect(page.getByRole('heading', { name: 'Overview' })).toBeVisible()
  await page.keyboard.press('Tab')
  await expect(page.getByRole('link', { name: 'Skip to content' })).toBeFocused()
  await page.getByRole('link', { name: 'Accounts' }).press('Enter')
  await expect(page.getByRole('link', { name: 'Accounts' })).toHaveAttribute('aria-current', 'page')
  await expect(page.locator('main')).toBeFocused()
})

test('S2-icon the mark is in the tab, on sign-in and in the sidebar, collapsed or not', async ({ page }) => {
  await stub(page)
  await page.goto('/')
  for (const rel of ['icon', 'apple-touch-icon']) {
    const href = await page.locator(`link[rel="${rel}"]`).getAttribute('href')
    expect((await page.request.get(href!)).headers()['content-type'], rel).toMatch(/^image\//)
  }
  const mark = page.locator('img[src="/icon.svg"]')
  await expect(mark).toBeVisible()
  await signIn(page)
  await expect(mark).toBeVisible()
  await page.getByRole('button', { name: 'Collapse sidebar' }).click()
  await expect(mark).toBeVisible()
  await expect(page.getByRole('button', { name: 'Expand sidebar' })).toBeInViewport({ ratio: 1 })
})
