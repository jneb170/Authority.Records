import { createHmac } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import type { BrowserContext, Locator, Page } from '@playwright/test';
import { expect, test } from './test';

/**
 * Signs in as a new demo visitor (each one is its own account: its own locks and create quota) through the first page's
 * "Explore the live demo", which lands on the home page, then opens the incident list, where the specs start.
 * A supervisor unless `role` says otherwise.
 */
export async function signInAsVisitor(page: Page, role?: 'Patrol officer' | 'Records clerk') {
  await page.goto('/account/login');
  // The radio button itself: on a phone it lies over the role's name, which then takes no press.
  if (role) await page.getByRole('group', { name: 'Choose your role' }).getByRole('radio', { name: role }).check();
  await page.getByRole('button', { name: 'Explore the live demo' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  await page.goto('/app/incidents');
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
}

/** Opens the menu's Administration group, which starts folded: until then its links are not on the page. */
export async function openAdministration(page: Page) {
  const heading = page.getByRole('navigation', { name: 'Primary' }).getByRole('button', { name: /^Administration/ });
  await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

/**
 * The menu with every group of it open. Most start folded, by the person's job (web/src/layout/dailyWork.ts), and a folded
 * group's links are not on the page: so also before saying that an entry is NOT offered.
 */
export async function openWholeMenu(page: Page): Promise<Locator> {
  const menu = page.getByRole('navigation', { name: 'Primary' });
  await expect(menu.getByRole('link').first()).toBeVisible();
  // A heading's own button: the theme and density under the last one are buttons too.
  const folded = menu.locator('h2 button[aria-expanded="false"]');
  while ((await folded.count()) > 0) await folded.first().click();
  return menu;
}

/** Opens a screen from the menu by its entry's exact name, wherever the person's menu has it. */
export async function followMenu(page: Page, entry: string) {
  const menu = await openWholeMenu(page);
  await menu.getByRole('link', { name: entry, exact: true }).click();
}

/** The two reads of the home page's numbers (features/home/numbers.ts). */
const homeNumberReads = /\/api\/v1\/(analytics\/summary|reports\/standard\/offenses-by-period-and-area\/run)(\?|$)/;

/**
 * Fails the test on any console error, uncaught exception or CSP violation, except the 401 the browser logs for the
 * first /auth/me before anyone has signed in, the 404 of an incident with no case (the incident screen's case card), the 503 of the
 * home page's numbers while a new database's report figures are first built, and the refusals a test provokes on purpose (`expectedStatuses`, such as
 * 409 for a lock someone else holds), which the browser also logs as console errors. `cutsConnection`: the test takes the
 * browser offline, and the requests that fails are logged too.
 */
export function watchForErrors(
  page: Page,
  expectedStatuses: number[] = [],
  { cutsConnection = false } = {},
): () => void {
  const errors: string[] = [];
  const expected = [401, ...expectedStatuses];
  page.on('pageerror', (e) => errors.push(`pageerror: ${e.message}`));
  page.on('console', (m) => {
    if (m.type() !== 'error') return;
    if (cutsConnection && m.text().includes('ERR_INTERNET_DISCONNECTED')) return;
    if (expected.some((status) => m.text().includes(`status of ${status}`))) return;
    // An incident without a case: the API's documented answer to the case card's read (404), which the browser logs.
    if (m.text().includes('status of 404') && /\/incidents\/by-number\/\d+\/case$/.test(m.location().url)) return;
    // The home page's numbers until the agency's report figures are first built, on a new database: the API's documented
    // answer (503 report-facts-building), which the page words as "being prepared" and the browser logs. The console gives
    // no code, so the answer itself is read below.
    if (m.text().includes('status of 503') && homeNumberReads.test(m.location().url)) return;
    errors.push(`console: ${m.text()}`);
  });
  page.on('response', async (r) => {
    if (r.status() !== 503 || !homeNumberReads.test(r.url()) || expected.includes(503)) return;
    // Null when the page was left before the body could be read, which says nothing either way.
    const body = await r.text().catch(() => null);
    if (body !== null && !body.includes('"report-facts-building"'))
      errors.push(`503 from ${r.url()}: ${body.slice(0, 200)}`);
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

/**
 * A part of the incident on screen, by its heading. One that holds nothing is folded into "Not on this report" (roadmap
 * 4.13), so it is gone to from the Sections menu, which opens it; one that is there already just takes the focus.
 */
export async function openPart(page: Page, name: string): Promise<Locator> {
  await page.getByRole('button', { name: 'Sections' }).click();
  await page.getByRole('menuitem', { name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 2, name, exact: true })).toBeFocused();
  return page.getByRole('region', { name, exact: true });
}

/**
 * Opens a person, an item or a vehicle of a report: each is a short row, which opens in place to the rest and to what may
 * be done (roadmap 4.13), and so does the state report (region "NIBRS"), which is one line. What is open already is left as
 * it is.
 */
export async function openRow(row: Locator) {
  await expect(row).toBeVisible();
  const open = row.getByRole('button', { name: /^Open / });
  if ((await open.count()) > 0) await open.click();
  await expect(open).toHaveCount(0);
}

/**
 * Opens a part of the report's own form while the report is edited (roadmap 4.13, D6): "Report numbers", "When and where",
 * "Officers", "Offenses" or "Description". Each stands where it is read, as text, with a Change button that puts its fields
 * there. One that is open already (a draft opens what it lacks, and what is not saved stays open) is left as it is. A
 * description nobody wrote is folded into "Not on this report", and is gone to from the Sections menu, which opens it.
 */
export async function changePart(page: Page, name: string): Promise<Locator> {
  const part = page.getByRole('region', { name, exact: true });
  const folded = page
    .getByRole('region', { name: 'Not on this report' })
    .getByRole('button', { name: 'Add a description' });
  await expect((name === 'Description' ? part.or(folded) : part).first()).toBeVisible();
  if (!(await part.isVisible())) await openPart(page, name);
  const change = part.getByRole('button', { name: `Change ${name}`, exact: true });
  if ((await change.count()) > 0) await change.click();
  await expect(change).toHaveCount(0);
  return part;
}

/**
 * Presses Modify on the incident on screen, as a user does: where the report is approved (roadmap 1.1 PR 3), Modify asks
 * why first, so the reason dialog is answered with `reason`. Whether it asks is the screen's to decide (it asks the
 * server when Modify is pressed), so this waits for what the screen does: the dialog, editing, or the banner's refusal
 * (someone else holds the report), and answers the dialog only if it opens.
 */
export async function pressModify(page: Page, reason = 'Correcting the report in an end-to-end test.') {
  const dialog = page.getByRole('dialog', { name: 'Change an approved report?' });
  const editing = page.getByText('You are editing');
  const refused = page.getByRole('alert').filter({ hasText: /is editing this|Could not lock|could not be reached/ });
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(dialog.or(editing).or(refused).first()).toBeVisible();
  if (!(await dialog.isVisible())) return;
  await dialog.getByRole('textbox', { name: /Why are you changing it/ }).fill(reason);
  await dialog.getByRole('button', { name: 'Change the report' }).click();
  await expect(dialog).toHaveCount(0);
}

/** The signed-in user's display name, as other users' lock refusals name them. */
export async function displayNameOf(page: Page): Promise<string> {
  const me = (await (await page.request.get('/api/v1/auth/me')).json()) as { displayName: string };
  return me.displayName;
}

// The local admin's two-step sign-in key, shared with the accessibility crawl (scripts/demo-browser/a11y.js), which
// enrols the admin on a fresh database and keeps the key here for later runs.
const adminKeyFile = join(process.env.DEMO_WORK_DIR ?? '/tmp/authority-demo', 'a11y', 'admin-totp-key.txt');
// The local Super user's (scripts/run-local-demo.sh bootstraps it), and each account a test makes, kept the same way.
const keyFileOf = (email: string) =>
  join(
    process.env.DEMO_WORK_DIR ?? '/tmp/authority-demo',
    'e2e',
    `${email.replace(/[^a-z0-9.-]/gi, '_')}-totp-key.txt`,
  );

/** RFC 6238 (HMAC-SHA1, 30 s, 6 digits) from a base32 key, as a11y.js computes it, for one 30-second step. */
function totp(base32: string, step: number): string {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const c of base32.replace(/[\s=-]/g, '').toUpperCase()) bits += alphabet.indexOf(c).toString(2).padStart(5, '0');
  const key = Buffer.from((bits.match(/.{8}/g) ?? []).map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(step));
  const h = createHmac('sha1', key).update(counter).digest();
  const o = (h[h.length - 1] ?? 0) & 0xf;
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1000000).padStart(6, '0');
}

/**
 * A two-step code of the key in `keyFile` that was not given before: the server accepts each code once (roadmap 1.5 PR 5a).
 * The last step given is kept beside the key, where a11y.js keeps it too. The server takes the step ahead as well as the
 * current one, so a second sign-in within half a minute does not wait; a third waits for the clock, and the test's time
 * limit grows by as much.
 */
async function nextTwoStepCode(keyFile: string): Promise<string> {
  const stepMs = 30_000;
  const lastStepFile = `${keyFile}.last-step`;
  const last = existsSync(lastStepFile) ? Number(readFileSync(lastStepFile, 'utf8')) : 0;
  const step = Math.max(Math.floor(Date.now() / stepMs), last + 1);
  const wait = (step - 1) * stepMs - Date.now();
  if (wait > 0) {
    test.setTimeout(test.info().timeout + wait + 250);
    await new Promise((resolve) => setTimeout(resolve, wait + 250));
  }
  writeFileSync(lastStepFile, String(step));
  return totp(readFileSync(keyFile, 'utf8').trim(), step);
}

/** A two-step code of the local administrator's that was not used yet, once `signInAsAdmin` has enrolled it. */
export function adminTwoStepCode(): Promise<string> {
  return nextTwoStepCode(adminKeyFile);
}

// The administrator's last sign-in, for the tests after it. Many tests sign the administrator in, and each code works once,
// so a sign-in for every test would wait up to half a minute for its code. Kept for five minutes only, so a page still
// meets a session as fresh as a test expects.
const adminSessionFile = join(process.env.DEMO_WORK_DIR ?? '/tmp/authority-demo', 'e2e', 'admin-session.json');
const adminSessionMs = 5 * 60_000;

/** The administrator's next sign-in is a new one, for a test that leaves the session's times other than a sign-in does. */
export function forgetAdminSession() {
  rmSync(adminSessionFile, { force: true });
}

/** Carries on the administrator's last sign-in in this browser, on the page a sign-in lands on; false when it can't. */
async function resumeAdminSession(page: Page): Promise<boolean> {
  if (!existsSync(adminSessionFile)) return false;
  const saved = JSON.parse(readFileSync(adminSessionFile, 'utf8')) as {
    signedInAt: number;
    cookies: Awaited<ReturnType<BrowserContext['cookies']>>;
  };
  if (Date.now() - saved.signedInAt > adminSessionMs) return false;
  await page.context().addCookies(saved.cookies);
  // A test may have signed it out or moved the server's clock, and a fresh database knows nothing of it.
  const session = await page.request.get('/api/v1/auth/session');
  if (session.ok() && ((await session.json()) as { state: string }).state === 'active') {
    await page.goto('/');
    await expect(page).not.toHaveURL(/\/account\//i);
    return true;
  }
  await page.context().clearCookies();
  return false;
}

/**
 * Signs in as the local demo's administrator (admin@demo.authorityrecords.dev, DEMO_ADMIN_PASSWORD) on the Razor
 * sign-in page, through the two-step sign-in: enrolling it on a fresh database, as the accessibility crawl does. Within
 * five minutes of the last one, that session is carried on instead.
 */
export async function signInAsAdmin(page: Page) {
  if (await resumeAdminSession(page)) return;
  await signInWithPassword(
    page,
    'admin@demo.authorityrecords.dev',
    process.env.DEMO_ADMIN_PASSWORD ?? 'Orchard-Signal-Basalt-3',
    adminKeyFile,
  );
  mkdirSync(dirname(adminSessionFile), { recursive: true });
  writeFileSync(adminSessionFile, JSON.stringify({ signedInAt: Date.now(), cookies: await page.context().cookies() }));
}

/**
 * The local demo's Super user. scripts/run-local-demo.sh bootstraps it with DEMO_SUPER_PASSWORD, a temporary password
 * (roadmap 1.5, D14): the first sign-in sets `password`, its own, which every later sign-in uses.
 */
export const superAccount = {
  email: 'super@demo.authorityrecords.dev',
  bootstrapPassword: process.env.DEMO_SUPER_PASSWORD ?? 'Granite-Meadow-Lantern-5',
  password: process.env.DEMO_SUPER_OWN_PASSWORD ?? 'Granite-Meadow-Lantern-6',
};

/**
 * Signs in as the local demo's Super user, as the admin. With its own password; on a database where it has never signed in,
 * that is refused once and the bootstrap password signs in instead, setting its own on /account/set-password.
 */
export async function signInAsSuper(page: Page) {
  const keyFile = keyFileOf(superAccount.email);
  if (await submitPassword(page, superAccount.email, superAccount.password)) {
    await finishSignIn(page, superAccount.email, superAccount.password, keyFile);
    return;
  }
  await signInWithPassword(page, superAccount.email, superAccount.bootstrapPassword, keyFile, superAccount.password);
}

/** A two-step code, not used yet, of an account `signInWithPassword` has enrolled, such as the Super user. */
export async function twoStepCodeOf(email: string): Promise<string> {
  const keyFile = keyFileOf(email);
  if (!existsSync(keyFile)) throw new Error(`${email} needs a two-step code and ${keyFile} is missing.`);
  return nextTwoStepCode(keyFile);
}

/**
 * Signs `email` in on the Razor sign-in page with no return address, so it lands where a sign-in lands (the site's root),
 * through the two-step sign-in: the first time, enrolling it and keeping its key in `keyFile` for later runs. An account
 * whose password is temporary (roadmap 1.5, D14) is asked for its own first: `newPassword`, which it then has.
 */
export async function signInWithPassword(
  page: Page,
  email: string,
  password: string,
  keyFile = keyFileOf(email),
  newPassword?: string,
) {
  if (!(await submitPassword(page, email, password))) throw new Error(`${email} was refused at sign-in.`);
  await finishSignIn(page, email, password, keyFile, newPassword);
}

/**
 * Submits the Razor sign-in form; false when the sign-in page refused the password (it stays on /account/login itself, not
 * /account/login-mfa, where an enrolled account's accepted password goes).
 */
async function submitPassword(page: Page, email: string, password: string): Promise<boolean> {
  await page.goto('/Account/Login');
  await page.fill('input[name="Input.Email"]', email);
  await page.fill('input[name="Input.Password"]', password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await page.waitForLoadState('load');
  return new URL(page.url()).pathname.toLowerCase().replace(/\/$/, '') !== '/account/login';
}

/** The steps after an accepted password: a new password when one is required, then the second factor. */
async function finishSignIn(page: Page, email: string, password: string, keyFile: string, newPassword?: string) {
  const at = () => new URL(page.url()).pathname.toLowerCase();
  if (at().startsWith('/account/set-password')) {
    if (!newPassword) throw new Error(`${email} must set a new password, and the test gave none.`);
    await page.fill('input[name="Input.CurrentPassword"]', password);
    await page.fill('input[name="Input.NewPassword"]', newPassword);
    await page.fill('input[name="Input.ConfirmPassword"]', newPassword);
    await page.getByRole('button', { name: 'Set password and continue' }).click();
    await page.waitForURL((u) => !u.pathname.toLowerCase().startsWith('/account/set-password'), { timeout: 10000 });
    await page.waitForLoadState('load');
  }
  if (at().startsWith('/account/mfa')) {
    const key = (await page.locator('code[aria-label="Setup key"]').innerText()).trim();
    mkdirSync(dirname(keyFile), { recursive: true });
    writeFileSync(keyFile, key);
    await page.fill('input[name="Input.Code"]', await nextTwoStepCode(keyFile));
    await page.getByRole('button', { name: 'Turn on two-step sign-in' }).click();
    await page.getByRole('link', { name: /I've saved my codes/ }).click();
  } else if (at().startsWith('/account/login-mfa')) {
    if (!existsSync(keyFile)) throw new Error(`${email} needs a two-step code and ${keyFile} is missing.`);
    await page.fill('input[name="Input.Code"]', await nextTwoStepCode(keyFile));
    await page.getByRole('button', { name: 'Verify' }).click();
  }
  await page.waitForLoadState('load');
  await expect(page).not.toHaveURL(/\/account\//i);
}

/** One setting as `GET /api/v1/configuration/settings` lists it: `storedValue` is null while the agency uses the default. */
export interface AgencySetting {
  key: string;
  storedValue: string | null;
  effectiveValue: string | null;
}

/** The headers an unsafe /api/v1 request needs: the antiforgery token for the signed-in user. */
export async function antiforgery(page: Page): Promise<Record<string, string>> {
  const token = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [token.headerName]: token.requestToken };
}

/**
 * One of the agency's settings, through the settings API (roadmap 1.26) rather than the Agency Settings page, whose
 * layout changes. Needs a user with config.read, such as the administrator.
 */
export async function agencySetting(page: Page, key: string): Promise<AgencySetting> {
  const response = await page.request.get('/api/v1/configuration/settings');
  expect(response.status(), await response.text()).toBe(200);
  const body = (await response.json()) as { areas: { settings: AgencySetting[] }[] };
  const setting = body.areas.flatMap((a) => a.settings).find((s) => s.key === key);
  if (!setting) throw new Error(`The settings API lists no setting ${key}.`);
  return setting;
}

/** Changes one of the agency's settings through the settings API, as its administrator (admin.config). */
export async function setAgencySetting(page: Page, key: string, value: string): Promise<void> {
  const response = await page.request.put(`/api/v1/configuration/settings/${encodeURIComponent(key)}`, {
    headers: await antiforgery(page),
    data: { value },
  });
  expect(response.status(), await response.text()).toBe(204);
}

/** Puts one of the agency's settings back to its default (removes the stored value), as its administrator. */
export async function resetAgencySetting(page: Page, key: string): Promise<void> {
  const response = await page.request.delete(`/api/v1/configuration/settings/${encodeURIComponent(key)}`, {
    headers: await antiforgery(page),
  });
  expect(response.status(), await response.text()).toBe(204);
}

/** Puts a setting back as `agencySetting` read it: the stored value, or the default when none was stored. */
export async function restoreAgencySetting(page: Page, setting: AgencySetting): Promise<void> {
  if (setting.storedValue === null) await resetAgencySetting(page, setting.key);
  else await setAgencySetting(page, setting.key, setting.storedValue);
}

/**
 * Switches one of the agency's modules on or off through the modules API (roadmap 1.3), as its administrator, and
 * answers whether the agency had it switched on before, so a test can put it back in a finally.
 */
export async function setModule(page: Page, key: string, enabled: boolean): Promise<boolean> {
  const list = await page.request.get('/api/v1/modules');
  expect(list.status(), await list.text()).toBe(200);
  const modules = (await list.json()) as { key: string; isSwitchedOn: boolean; version: number }[];
  const module = modules.find((m) => m.key === key);
  if (!module) throw new Error(`The modules API lists no module ${key}.`);
  if (module.isSwitchedOn !== enabled) {
    const response = await page.request.put(`/api/v1/modules/${encodeURIComponent(key)}`, {
      headers: await antiforgery(page),
      // Switching one on gives back what it opens: confirmed here, as the screen asks (roadmap 1.3R, R10).
      data: { enabled, expectedVersion: module.version, confirmRestrictedAccess: enabled },
    });
    expect(response.status(), await response.text()).toBe(200);
  }
  return module.isSwitchedOn;
}

/** Taps to a section by the Sections menu (the field tests); its heading takes the focus, clear of the header and the bar. */
export async function goToSection(page: Page, name: string) {
  await page.getByRole('button', { name: 'Sections' }).tap();
  await page.getByRole('menuitem', { name, exact: true }).tap();
  const heading = page.getByRole('heading', { level: 2, name, exact: true });
  await expect(heading).toBeFocused();
  await expect(heading).toBeInViewport({ ratio: 1 });
}

/**
 * Scrolls a field into view, waits until that scroll has been delivered to the page, then focuses it. A scroll's
 * event reaches the page when its next frame is rendered, which on a busy runner can be after the keys that follow
 * the focus: the picker has opened by then, and React Aria closes a popover when the page under it scrolls, so the
 * list never shows the answer. (A person cannot type within a frame of a scroll, so this is the test's race only.)
 */
export async function focusInView(field: Locator): Promise<void> {
  await expect(field).toBeVisible();
  await field.evaluate(async (el) => {
    // `scrollend` follows the scroll event, whichever element scrolled. Two frames also do (a scroll's event is
    // dispatched in the next frame's rendering step, before its animation callbacks), so a missing `scrollend`
    // cannot hang the test.
    const ended = new Promise<void>((resolve) =>
      addEventListener('scrollend', () => resolve(), { once: true, capture: true }),
    );
    const frames = new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve())));
    el.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
    // Also when nothing moved: a page that puts the focus in the field itself has scrolled to it already, and that
    // scroll's event may still be on its way.
    await Promise.race([ended, frames]);
  });
  await field.focus();
}

/** A user the Users screen opens (classic B1b): the role is its name as the dialog shows it ("Auditor", "Patrol officer"). */
export interface NewUser {
  firstName: string;
  lastName: string;
  email: string;
  role: string;
  /** A second role, for what no role holds alone. */
  alsoRole?: string;
}

/**
 * Opens an account on the React Users screen as the signed-in administrator, in the demo agency with its role, and returns
 * the temporary password the screen shows once (roadmap 1.5, D14), after pressing Done, which takes it off the screen.
 */
export async function createUserOnUsersScreen(page: Page, user: NewUser): Promise<string> {
  await page.goto('/app/admin/users');
  await expect(page.getByRole('heading', { level: 1, name: 'Users' })).toBeVisible();
  await page.getByRole('button', { name: /New user/ }).click();
  const dialog = page.getByRole('dialog', { name: 'New user' });
  await dialog.getByRole('textbox', { name: /^First name/ }).fill(user.firstName);
  await dialog.getByRole('textbox', { name: /^Last name/ }).fill(user.lastName);
  await dialog.getByRole('textbox', { name: /^Email/ }).fill(user.email);
  await dialog.getByRole('button', { name: /Primary agency/ }).click();
  await page.getByRole('option', { name: 'Demo Police Department', exact: true }).click();
  // A React Aria checkbox: Space on the box, as from the keyboard.
  for (const name of [user.role, user.alsoRole].filter((r) => r !== undefined)) {
    const role = dialog.getByRole('checkbox', { name, exact: true });
    await role.focus();
    await page.keyboard.press('Space');
    await expect(role).toBeChecked();
  }
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('User created successfully.')).toBeVisible();
  const shown = page.getByRole('region', { name: `Temporary password for ${user.firstName} ${user.lastName}` });
  await expect(shown.getByText('The user must change it at first sign-in, within 7 days.')).toBeVisible();
  const password = (await shown.getByLabel('Temporary password').innerText()).trim();
  await shown.getByRole('button', { name: 'Done' }).click();
  await expect(shown).toHaveCount(0);
  return password;
}

/**
 * A draft arrest of the test's own, made through the API (the demo seeds only a few arrests, and tests that lock
 * them would meet each other and the axe crawl). A visitor's create quota allows it.
 */
export async function createArrest(page: Page, also: object = {}): Promise<{ id: string; recordNumber: number }> {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const names = (await (await page.request.get('/api/v1/names?NameType=Person&PageSize=50')).json()) as {
    items: { id: string; dateOfBirth: string | null }[];
  };
  // An adult: the newest person may be a juvenile (the demo seeds one), whose arrest asks other custody questions.
  const adult = names.items.find((n) => n.dateOfBirth && n.dateOfBirth < '2000');
  expect(adult, 'an adult in the name index').toBeDefined();
  const response = await page.request.post('/api/v1/arrests', {
    headers: { [anti.headerName]: anti.requestToken },
    data: { nameId: adult?.id, arrestedAt: '2026-11-20T14:30:00', ...also },
  });
  expect(response.status(), await response.text()).toBe(201);
  return (await response.json()) as { id: string; recordNumber: number };
}

/**
 * A Draft incident of the test's own, so the link does not depend on the seeded reports or their review status. Its
 * description carries a word no other incident has (`token`), so a search finds it and only it, however many incidents
 * exist and however the search orders or caps its results. Letters only: a long run of digits is held back by the
 * picker's SSN guard (searchTerm.ts), and an ID or number can also match other incidents' numbers.
 */
export async function createIncident(
  page: Page,
  /** Letters only, naming the test, at the start of the token. */
  prefix = 'arrlink',
  /** The description's words before the token. */
  words = 'Arrest link e2e',
): Promise<{ id: string; recordNumber: number; label: string; token: string; createAnswer: string }> {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const token = `${prefix}${`${Date.now()}${Math.floor(Math.random() * 1000)}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;
  const description = `${words} ${token}`;
  const response = await page.request.post('/api/v1/incidents', {
    headers: { [anti.headerName]: anti.requestToken },
    data: { incidentNum: '', localNum: '', cfsNum: '', description },
  });
  const createAnswer = `${response.status()} ${await response.text()}`;
  expect(response.status(), createAnswer).toBe(201);
  const created = (await response.json()) as { id: string; recordNumber: number; details?: { incidentNum?: string } };
  const incidentNum = created.details?.incidentNum ?? '';
  return {
    id: created.id,
    recordNumber: created.recordNumber,
    label: incidentNum || `Incident ${created.recordNumber}`,
    token,
    createAnswer,
  };
}

/**
 * A draft of the test's own with everything submitting needs (a location, when it occurred, a narrative), written by
 * `page`'s visitor over the API. Not a seeded draft: another spec or the crawl may hold a seeded report's lock (a
 * release on closing the page can be lost on a busy runner), and a test that left a submission behind would block the
 * next run.
 */
export async function createReadyDraft(page: Page): Promise<string> {
  const headers = await antiforgery(page);
  const send = async (method: 'post' | 'put' | 'delete', url: string, data?: object) => {
    const response = await page.request[method](url, { headers, data });
    expect(response.ok(), `${method.toUpperCase()} ${url}: ${response.status()} ${await response.text()}`).toBe(true);
    return response;
  };
  const created = (await (
    await send('post', '/api/v1/incidents', { description: `Review e2e ${Date.now()}` })
  ).json()) as { id: string; version: string; details: { incidentNum: string } };
  const location = (await (
    await send('post', '/api/v1/locations', { streetAddress: `${Date.now()} Review Way`, city: 'Plano' })
  ).json()) as { id: string };
  await send('post', `/api/v1/incidents/${created.id}/lock`);
  await send('put', `/api/v1/incidents/${created.id}`, {
    incidentNum: created.details.incidentNum,
    expectedVersion: created.version,
    description: 'Damage to a parked car, reported by its owner.',
    locationId: location.id,
    occurredOn: new Date(Date.now() - 60 * 60 * 1000).toISOString(),
  });
  await send('post', `/api/v1/incidents/${created.id}/narratives`, { title: 'Initial', content: 'Officer arrived.' });
  await send('delete', `/api/v1/incidents/${created.id}/lock`);
  return created.id;
}

/** One step of an incident's supervisor review, over the API as `page`'s user. */
export async function reviewStep(page: Page, id: string, step: 'submit' | 'withdraw' | 'approve', body: object) {
  return page.request.post(`/api/v1/incidents/${id}/review/${step}`, { headers: await antiforgery(page), data: body });
}

/**
 * Waits until the incident search returns the test's own incident. The search reads the IncidentReadModels projection,
 * which the in-process event dispatch writes after the create commits (and the outbox retries if that dispatch fails),
 * so a new incident can be missing from it for a moment. A bounded wait for the projection, not a longer UI timeout;
 * on failure it says what the server last answered.
 */
export async function waitUntilSearchable(page: Page, incident: { id: string; token: string }) {
  const deadline = Date.now() + 30_000;
  let last = '';
  for (;;) {
    const r = await page.request.get(`/api/v1/incidents/search?Q=${encodeURIComponent(incident.token)}&PageSize=10`);
    const body = await r.text();
    last = `${r.status()} ${body}`;
    if (
      r.ok() &&
      ((JSON.parse(body) as { page?: { items?: { id: string }[] } }).page?.items ?? []).some(
        (i) => i.id === incident.id,
      )
    )
      return;
    if (Date.now() > deadline)
      throw new Error(
        `The incident search (IncidentReadModels projection) did not return incident ${incident.id} within 30 s. Last answer: ${last}`,
      );
    await page.waitForTimeout(500);
  }
}

/** Attaches what a failed lookup needs to be read: the server's answers, and who was signed in (a wrong user or quota). */
export async function attachDiagnostics(page: Page, parts: Record<string, string>) {
  const me = await page.request.get('/api/v1/auth/me').catch(() => undefined);
  const all = { ...parts, 'GET /auth/me': me ? `${me.status()} ${await me.text()}` : 'No answer.' };
  for (const [name, body] of Object.entries(all)) await test.info().attach(name, { body, contentType: 'text/plain' });
}

/**
 * Fills a date and time (the DateTimeField: the date with the browser's date control, the time typed) labelled
 * `label` inside `scope` (a page or a dialog) with "yyyy-mm-ddThh:mm".
 */
export async function fillDateTime(scope: Page | Locator, label: string, value: string): Promise<void> {
  const [date = '', time = ''] = value.split('T');
  await scope.getByLabel(`${label}, date`, { exact: true }).fill(date);
  const timePart = scope.getByRole('textbox', { name: `${label}, time`, exact: true });
  await timePart.fill(time);
  await timePart.blur();
}

/**
 * Waits until the part has finished moving, so that a place measured on it is where the mouse or the finger then meets it: its
 * animations, and then its place itself, the same in four frames running, since a script moves a list to where it fits.
 */
export async function standsStill(part: Locator): Promise<void> {
  await part.evaluate(async (el) => {
    await Promise.all(el.getAnimations().map((move) => move.finished));
    let last = '';
    for (let same = 0; same < 3;) {
      await new Promise(requestAnimationFrame);
      const { x, y, width, height } = el.getBoundingClientRect();
      const now = [x, y, width, height].join();
      same = now === last ? same + 1 : 0;
      last = now;
    }
  });
}

/** Types into a picker and chooses the first result with the keyboard. */
export async function chooseFirst(page: Page, picker: string, text: string) {
  const box = page.getByRole('combobox', { name: picker });
  // Focus, then type as a user does: fill() may scroll the page after the list has opened, and React Aria closes a
  // popover when the page under it scrolls.
  await box.clear();
  // The lookup's answer for the whole term, attached on failure with the signed-in user: an empty answer is the
  // server (or its data), a result not shown the picker.
  const term = `=${encodeURIComponent(text).toLowerCase()}`;
  const answered = page
    .waitForResponse((r) => r.url().includes('/api/v1/') && new URL(r.url()).search.toLowerCase().includes(term))
    .catch(() => undefined);
  await page.keyboard.type(text);
  try {
    // Wait for a result (the list's "Searching…" line is an option to the accessibility tree too). Not the picker's
    // own action ("New location from “Ave”…"), which matches the typed text and is listed before the answer comes:
    // ArrowDown and Enter would then start a new location instead of choosing one.
    await expect(
      page
        .getByRole('option')
        .filter({ hasText: new RegExp(text, 'i') })
        .filter({ hasNotText: /^New \w+ from “/ })
        .first(),
    ).toBeVisible();
  } catch (e) {
    const r = await answered;
    const me = await page.request.get('/api/v1/auth/me').catch(() => undefined);
    await test.info().attach(`The ${picker} lookup for "${text}"`, {
      body: r ? `${r.status()} ${r.url()}\n${await r.text()}` : 'No lookup response with the term was seen.',
      contentType: 'text/plain',
    });
    await test.info().attach('GET /auth/me', {
      body: me ? `${me.status()} ${await me.text()}` : 'No answer.',
      contentType: 'text/plain',
    });
    throw e;
  }
  await box.press('ArrowDown');
  await box.press('Enter');
}
