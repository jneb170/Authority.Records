// End-to-end tests of the React app against the real, published host (scripts/run-local-demo.sh): the same
// production-equivalent instance the demo checks use. Start it first, then `npm run e2e` (E2E_BASE overrides
// http://127.0.0.1:8080). See .claude/skills/frontend-conventions/SKILL.md, "Testing a screen".
import { defineConfig, devices } from '@playwright/test';

export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  expect: { timeout: 10_000 },
  fullyParallel: false,
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: process.env.E2E_BASE ?? 'http://127.0.0.1:8080',
    trace: 'off',
    screenshot: 'only-on-failure',
    // Not UTC and not the demo agency's zone, so a time read in the browser's zone instead of the agency's shows up.
    timezoneId: 'America/Los_Angeles',
  },
  projects: [
    {
      name: 'desktop',
      use: { ...devices['Desktop Chrome'], viewport: { width: 1280, height: 800 } },
      // Roadmap 1.23 D6: the keyboard paths run at the laptop profile, and the field tests (taps) need a touch screen.
      testIgnore: /(keyboard-paths|field-.*)\.spec\.ts/,
    },
    // Roadmap 1.23 (D6): a phone, a tablet held upright and a touch laptop, each with a touch screen, run the layout
    // tests; the phone and the tablet also run the field tests, the laptop the keyboard paths (R6, R7).
    { name: 'phone', use: { ...devices['Pixel 7'] }, testMatch: /(layout|field-.*)\.spec\.ts/ },
    {
      name: 'tablet',
      use: { ...devices['Desktop Chrome'], viewport: { width: 768, height: 1024 }, hasTouch: true },
      testMatch: /(layout|field-.*)\.spec\.ts/,
    },
    {
      name: 'laptop',
      use: { ...devices['Desktop Chrome'], viewport: { width: 1366, height: 768 }, hasTouch: true },
      testMatch: /(layout|keyboard-paths)\.spec\.ts/,
    },
  ],
});
