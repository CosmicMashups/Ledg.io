import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: 'e2e',
  // the screens tests scan several pages in two themes, which can pass 30 seconds on a loaded machine
  timeout: 90_000,
  // on CI a failing test is named in the run's annotations, not only in its log
  reporter: process.env.CI ? [['github'], ['line']] : 'list',
  use: { contextOptions: { reducedMotion: 'reduce' }, baseURL: 'http://localhost:4173' },
  webServer: { command: 'npx vite preview --port 4173 --strictPort', url: 'http://localhost:4173', reuseExistingServer: false },
})
