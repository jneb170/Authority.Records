import { createHmac } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { expect, type Page } from '@playwright/test';

/**
 * Signs in as a new demo visitor (each one is its own account: its own locks and create quota) through the sign-in
 * screen's "Explore the live demo", and waits for the incident list.
 */
export async function signInAsVisitor(page: Page) {
  await page.goto('/app/sign-in');
  await page.getByRole('button', { name: 'Explore the live demo' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
}

/**
 * Fails the test on any console error, uncaught exception or CSP violation, except the 401 the browser logs for the
 * first /auth/me before anyone has signed in, and the refusals a test provokes on purpose (`expectedStatuses`, such as
 * 409 for a lock someone else holds), which the browser also logs as console errors.
 */
export function watchForErrors(page: Page, expectedStatuses: number[] = []): () => void {
  const errors: string[] = [];
  const expected = [401, ...expectedStatuses];
  page.on('pageerror', (e) => errors.push(`pageerror: ${e.message}`));
  page.on('console', (m) => {
    if (m.type() !== 'error') return;
    if (expected.some((status) => m.text().includes(`status of ${status}`))) return;
    errors.push(`console: ${m.text()}`);
  });
  void page.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (e) =>
      console.error(`CSP violation: ${e.violatedDirective} ${e.blockedURI}`),
    );
  });
  return () => expect(errors, errors.join('\n')).toEqual([]);
}

/**
 * Opens an incident in the list that nobody has locked and that can be edited (Draft or Open). `which` picks a
 * different one per test, so tests that leave a record locked (or whose lock is still being released) do not meet
 * each other.
 */
export async function openFreeIncident(page: Page, which = 0) {
  await page
    .locator('[role="row"][data-href]')
    .filter({ hasText: 'Not locked' })
    .filter({ has: page.getByRole('gridcell').filter({ hasText: /^(Draft|Open)$/ }) })
    .nth(which)
    .click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
}

/** The signed-in user's display name, as other users' lock refusals name them. */
export async function displayNameOf(page: Page): Promise<string> {
  const me = (await (await page.request.get('/api/v1/auth/me')).json()) as { displayName: string };
  return me.displayName;
}

// The local admin's two-step sign-in key, shared with the accessibility crawl (scripts/demo-browser/a11y.js), which
// enrols the admin on a fresh database and keeps the key here for later runs.
const adminKeyFile = join(process.env.DEMO_WORK_DIR ?? '/tmp/authority-demo', 'a11y', 'admin-totp-key.txt');

/** RFC 6238 (HMAC-SHA1, 30 s, 6 digits) from a base32 key, as a11y.js computes it. */
function totp(base32: string): string {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const c of base32.replace(/[\s=-]/g, '').toUpperCase()) bits += alphabet.indexOf(c).toString(2).padStart(5, '0');
  const key = Buffer.from((bits.match(/.{8}/g) ?? []).map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const h = createHmac('sha1', key).update(counter).digest();
  const o = (h[h.length - 1] ?? 0) & 0xf;
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1000000).padStart(6, '0');
}

/**
 * Signs in as the local demo's administrator (admin@demo.authorityrecords.dev, DEMO_ADMIN_PASSWORD) on the Razor
 * sign-in page, through the two-step sign-in: enrolling it on a fresh database, as the accessibility crawl does.
 */
export async function signInAsAdmin(page: Page) {
  await page.goto('/Account/Login');
  await page.fill('input[name="Input.Email"]', 'admin@demo.authorityrecords.dev');
  await page.fill('input[name="Input.Password"]', process.env.DEMO_ADMIN_PASSWORD ?? 'Local-Admin-1!');
  await page.getByRole('button', { name: 'Sign In', exact: true }).click();
  await page.waitForLoadState('load');
  const at = () => new URL(page.url()).pathname.toLowerCase();
  if (at().startsWith('/account/mfa')) {
    const key = (await page.locator('code[aria-label="Setup key"]').innerText()).trim();
    mkdirSync(dirname(adminKeyFile), { recursive: true });
    writeFileSync(adminKeyFile, key);
    await page.fill('input[name="Input.Code"]', totp(key));
    await page.getByRole('button', { name: 'Turn on two-step sign-in' }).click();
    await page.getByRole('link', { name: /I've saved my codes/ }).click();
  } else if (at().startsWith('/account/login-mfa')) {
    if (!existsSync(adminKeyFile)) throw new Error(`The admin needs a two-step code and ${adminKeyFile} is missing.`);
    await page.fill('input[name="Input.Code"]', totp(readFileSync(adminKeyFile, 'utf8').trim()));
    await page.getByRole('button', { name: 'Verify' }).click();
  }
  await page.waitForLoadState('load');
  await expect(page).not.toHaveURL(/\/account\//i);
}

function settingRow(page: Page, key: string) {
  return page.getByRole('row').filter({ has: page.locator('small', { hasText: new RegExp(`^${key}$`) }) });
}

/** One of the demo agency's settings, from the classic Agency Configurations page (the demo seeds the tests' ones). */
export async function agencySetting(page: Page, key: string): Promise<string> {
  await page.goto('/admin/configurations');
  return (await settingRow(page, key).locator('code').innerText()).trim();
}

/** Changes one of the demo agency's settings on the classic Agency Configurations page, as its administrator would. */
export async function setAgencySetting(page: Page, key: string, value: string): Promise<void> {
  await page.goto('/admin/configurations');
  const row = settingRow(page, key);
  const input = row.getByRole('textbox');
  // A Blazor page: the button works once its circuit is connected.
  await expect(async () => {
    await row.getByRole('button', { name: 'Edit' }).click();
    await expect(input).toBeVisible({ timeout: 1_000 });
  }).toPass();
  await input.fill(value);
  await row.getByRole('button', { name: 'Save' }).click();
  await expect(row.locator('code')).toHaveText(value);
}
