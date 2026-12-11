import AxeBuilder from '@axe-core/playwright'
import { expect, type Page, test } from '@playwright/test'

// The identity project and the API are stood in; the app is real.
const project = 'https://stub.supabase.co'
const jwt = ['{"alg":"HS256"}', JSON.stringify({ sub: 'u1', aal: 'aal2', amr: [], exp: 4102444800 }), 'sig']
  .map((p) => Buffer.from(p).toString('base64url')).join('.')

async function signIn(page: Page, isAdmin: boolean, alarms: { key: string; text: string }[]) {
  const asked: string[] = []
  const user = { id: 'u1', aud: 'authenticated', email: 'ana@example.test', factors: [{ id: 'f1', factor_type: 'totp', status: 'verified' }] }
  const session = { access_token: jwt, refresh_token: 'r', token_type: 'bearer', expires_in: 3600, expires_at: 4102444800, user }
  await page.route('**/config.json', (r) => r.fulfill({ json: { supabaseUrl: project, publishableKey: 'sb_publishable_stub' } }))
  await page.route(`${project}/auth/v1/**`, (r) => r.fulfill({ json: r.request().url().includes('/user') ? user : session }))
  await page.route('**/api/**', (r) => {
    const path = new URL(r.request().url()).pathname
    asked.push(path)
    if (path === '/api/me') return r.fulfill({ json: { id: 'm1', isAdmin, entities: [] } })
    if (path === '/api/alarms') return r.fulfill({ json: alarms })
    return r.fulfill({ json: [] })
  })
  await page.goto('/sign-in')
  await page.getByLabel('Email').fill('ana@example.test')
  await page.getByLabel('Password').fill('stub-password')
  await page.getByRole('button', { name: 'Sign in' }).click()
  return asked
}

for (const scheme of ['light', 'dark'] as const) {
  test(`S8-1 an alarm opens by itself and stays on the button after closing, ${scheme}`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: scheme })
    await signIn(page, true, [{ key: 'no-backup', text: 'No backup has succeeded.' }, { key: 'failed:objects', text: 'Job objects (a) failed: disk full' }])
    const dialog = page.getByRole('dialog', { name: 'Alarms' })
    await expect(dialog).toContainText('No recent backup')
    await expect(dialog).toContainText('The objects job failed')
    const found = (await new AxeBuilder({ page }).exclude('[data-live-announcer]').analyze()).violations
      .filter((v) => v.impact === 'serious' || v.impact === 'critical')
    expect(found.map((v) => v.id)).toEqual([])
    await page.screenshot({ path: `test-results/shots/alarms-${scheme}.png` })
    await dialog.getByRole('button', { name: 'Close' }).click()
    await expect(dialog).toBeHidden()
    // closing does not clear it, and the same problems do not open it again
    await page.reload()
    const bell = page.getByRole('button', { name: 'Alarms, 2 to look at' })
    await expect(bell).toBeVisible()
    await expect(dialog).toBeHidden()
    await bell.click()
    await expect(dialog).toContainText('disk full')
  })
}

test('S8-2 with nothing wrong the dialog stays shut and says so when opened', async ({ page }) => {
  await signIn(page, true, [])
  await page.getByRole('button', { name: 'Alarms', exact: true }).click()
  await expect(page.getByRole('dialog', { name: 'Alarms' })).toContainText('Nothing needs attention.')
})

test('S8-3 someone who is not an administrator has no alarm button and nothing is asked', async ({ page }) => {
  const asked = await signIn(page, false, [{ key: 'no-backup', text: 'No backup has succeeded.' }])
  await expect(page.getByRole('heading', { name: 'Overview' })).toBeVisible()
  await expect(page.getByRole('button', { name: /^Alarms/ })).toHaveCount(0)
  expect(asked).not.toContain('/api/alarms')
})
