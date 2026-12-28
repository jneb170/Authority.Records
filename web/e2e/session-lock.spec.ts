// The idle lock's screen in the React shell (roadmap 1.5 PR 3b), against a Development host with the test clock
// (scripts/run-local-demo.sh --test-clock; Modules.Records.UI/Endpoints/TestClockEndpoints.cs). The server's clock and the
// browser's (Playwright's clock) move forward together, so the page locks on its own timer as it would after half an hour
// without input. A Production host has no test clock (GET /test/clock answers 404), and there these tests are skipped:
// CI runs them in a step of their own against a host started with --test-clock (.github/workflows/a11y.yml).
import type { APIRequestContext, Page } from '@playwright/test';
import { expect, test } from './test';
import { adminTwoStepCode, forgetAdminSession, signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

const minute = 60_000;

/** The host's clock, read and moved through a context of its own: a locked session's cookie is refused there too. */
async function serverClock(request: APIRequestContext): Promise<{ nowUtc: string; offsetMinutes: number } | undefined> {
  const response = await request.get('/test/clock');
  return response.ok() ? ((await response.json()) as { nowUtc: string; offsetMinutes: number }) : undefined;
}

/**
 * Opens a page of the shell and waits until it has read the session's status (GET /api/v1/auth/session) and taken its
 * times from it: moving the clocks while that read is on its way would leave the page timing from the wrong offset.
 */
async function openShell(page: Page, path: string) {
  const statusRead = page.waitForResponse(
    (r) => new URL(r.url()).pathname === '/api/v1/auth/session' && r.request().method() === 'GET' && r.ok(),
  );
  await page.goto(path);
  await statusRead;
  await page.evaluate(() => new Promise((resolve) => setTimeout(resolve, 200)));
}

/** Time passes on the server and in the browser with no input: the page's timers that fall due run. */
async function letTimePass(request: APIRequestContext, page: Page, minutes: number) {
  const response = await request.post(`/test/clock/advance?minutes=${minutes}`);
  expect(response.status(), await response.text()).toBe(200);
  await page.clock.fastForward(minutes * minute);
}

test.beforeEach(async ({ request, page }) => {
  const clock = await serverClock(request);
  // CI's step for this spec sets E2E_REQUIRE_TEST_CLOCK, so a host started without the clock fails there, not skips.
  if (!clock && process.env.E2E_REQUIRE_TEST_CLOCK) throw new Error('The host has no test clock (GET /test/clock).');
  test.skip(!clock, 'Needs a Development host with the test clock (run-local-demo.sh --test-clock).');
  // Before the first page loads, so the app's timers run on it; time still flows as usual until a test moves it.
  await page.clock.install();
});

test.afterEach(async ({ request }) => {
  await request.post('/test/clock/reset');
  // An unlock at the moved clock is still to come at the one put back, so that session would count as just authenticated.
  forgetAdminSession();
});

const lockScreen = (page: Page) => page.getByRole('dialog', { name: 'Session locked' });

test('the page is covered at the lock time on its own timer, keeps its unsaved text, and Continue gives it back', async ({
  page,
  request,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openShell(page, '/app/incidents');
  // Into the form within the app, so the list is the entry before it in this page's own history.
  await page.getByRole('link', { name: /New incident/ }).click();
  await page.getByRole('link', { name: 'Start with a blank report' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New incident' })).toBeVisible();
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill('Typed before the lock, never saved.');
  const titleBefore = await page.title();

  // Half an hour and a minute without input, at the default lock (30 minutes).
  await letTimePass(request, page, 31);
  const lock = lockScreen(page);
  await expect(lock).toBeVisible();
  // The whole viewport is covered: the page, its header and navigation are hidden and inert, and the title is the lock's.
  await expect(page).toHaveTitle('Session locked — Authority Records');
  await expect(page.locator('#root')).toHaveAttribute('inert', '');
  await expect(page.locator('#root')).toHaveAttribute('aria-hidden', 'true');
  await expect(page.getByRole('navigation', { name: 'Primary' })).toBeHidden();
  await expect(description).toBeHidden();
  // The server agrees: the API refuses this session until it is unlocked.
  expect((await page.request.get('/api/v1/auth/me')).status()).toBe(401);
  // The browser's Back (to the list, within the app) does not move the page under the cover, nor open its "Leave
  // without saving?" prompt over the lock screen.
  await page.evaluate(() => history.back());
  await expect(page).toHaveURL(/\/app\/incidents\/new$/);
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(lock).toBeVisible();

  // A demo-button session unlocks with Continue, no password (D16).
  await expect(lock.getByRole('button', { name: 'Continue' })).toBeFocused();
  await lock.getByRole('button', { name: 'Continue' }).click();
  await expect(lock).toBeHidden();
  await expect(description).toBeVisible();
  await expect(description).toHaveValue('Typed before the lock, never saved.');
  await expect(description).toBeFocused();
  await expect(page).toHaveTitle(titleBefore);
  expect((await page.request.get('/api/v1/auth/me')).status()).toBe(200);
  noErrors();
});

test('Sign out on the lock screen goes to sign-in with no prompt, though the page under the cover holds unsaved text', async ({
  page,
  request,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openShell(page, '/app/incidents');
  await page.getByRole('link', { name: /New incident/ }).click();
  await page.getByRole('link', { name: 'Start with a blank report' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New incident' })).toBeVisible();
  await page.getByRole('textbox', { name: 'Description' }).fill('Typed before the lock, never saved.');

  await letTimePass(request, page, 31);
  const lock = lockScreen(page);
  await expect(lock).toBeVisible();
  await lock.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(page).toHaveURL(/\/app\/sign-in$/);
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(lock).toBeHidden();
  // Signed out, not still locked: the server answers that nobody is signed in.
  const me = await page.request.get('/api/v1/auth/me');
  expect(me.status()).toBe(401);
  expect(((await me.json()) as { code?: string }).code).toBe('unauthenticated');
  noErrors();
});

test('an account with a second factor unlocks with its password and code, and a wrong password keeps the cover', async ({
  page,
  request,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await openShell(page, '/app/');
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();

  await letTimePass(request, page, 31);
  const lock = lockScreen(page);
  await expect(lock).toBeVisible();
  // At the default limit the lock and the 30-minute mark coincide: both factors are asked (D5).
  await expect(lock.getByText(/away 30 minutes or more/)).toBeVisible();
  const password = lock.getByLabel(/^Password/);
  const code = lock.getByLabel(/Authenticator or recovery code/);
  await expect(password).toBeFocused();

  // A code works once (roadmap 1.5 PR 5a), but the wrong password is refused first, which leaves the code to be used.
  const twoStepCode = await adminTwoStepCode();
  await password.fill('not-the-password');
  await code.fill(twoStepCode);
  await lock.getByRole('button', { name: 'Unlock' }).click();
  await expect(lock.getByRole('alert')).toContainText('That password or code was not accepted.');
  await expect(lock).toBeVisible();

  await password.fill(process.env.DEMO_ADMIN_PASSWORD ?? 'Orchard-Signal-Basalt-3');
  await code.fill(twoStepCode);
  await lock.getByRole('button', { name: 'Unlock' }).click();
  await expect(lock).toBeHidden();
  await expect(page.getByRole('navigation', { name: 'Primary' })).toBeVisible();
  noErrors();
});

test('an administrator is asked for the password again before a change, and the change is then made', async ({
  page,
  request,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await openShell(page, '/app/admin/users');
  const confirm = page.getByRole('dialog', { name: 'Confirm it’s you' });

  // Past the fifteen minutes the sign-in counts for (roadmap 1.5 PR 7b), and well before the lock.
  await letTimePass(request, page, 16);
  await page.getByRole('button', { name: 'Edit Jordan Pell', exact: true }).click();
  const user = page.getByRole('dialog', { name: 'Edit Jordan Pell' });
  await user.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(confirm).toBeVisible();
  await expect(confirm.getByLabel(/Password/)).toBeFocused();

  // Cancel changes nothing and leaves the form as it was.
  await confirm.getByRole('button', { name: 'Cancel' }).click();
  await expect(user.getByText('Nothing was changed')).toBeVisible();

  await user.getByRole('button', { name: 'Save', exact: true }).click();
  await confirm.getByLabel(/Password/).fill(process.env.DEMO_ADMIN_PASSWORD ?? 'Orchard-Signal-Basalt-3');
  await confirm.getByRole('button', { name: 'Confirm' }).click();
  await expect(page.getByText('User updated successfully.')).toBeVisible();
  await expect(confirm).toBeHidden();

  // The password counts for the changes of the next minutes.
  await page.getByRole('button', { name: 'Edit Jordan Pell', exact: true }).click();
  await user.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(user).toBeHidden();
  await expect(confirm).toBeHidden();
  noErrors();
});

test('the two-step sign-in page asks for the password first, and then gives new recovery codes', async ({
  page,
  request,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await openShell(page, '/app/settings');
  await letTimePass(request, page, 16);

  await page.getByRole('main').getByRole('link', { name: 'Two-step sign-in' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Two-step sign-in' })).toBeVisible();
  const newCodes = page.getByRole('button', { name: 'Generate new recovery codes' });
  await expect(newCodes).toBeHidden();
  await expect(page.getByRole('button', { name: 'Set up a different authenticator app' })).toBeHidden();

  await page.getByRole('link', { name: 'Enter your password' }).click();
  await expect(page.getByRole('heading', { level: 1, name: "Confirm it's you" })).toBeVisible();
  await page.getByLabel('Password').fill(process.env.DEMO_ADMIN_PASSWORD ?? 'Orchard-Signal-Basalt-3');
  await page.getByRole('button', { name: 'Confirm' }).click();

  // Back on the page, with the change to be made.
  await newCodes.click();
  await expect(page.getByRole('list', { name: 'Recovery codes' }).getByRole('listitem')).toHaveCount(10);
  noErrors();
});

test('tabs of one session lock and unlock together', async ({ page, context, request }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openShell(page, '/app/incidents');
  const other = await context.newPage();
  const noErrorsThere = watchForErrors(other);
  await openShell(other, '/app/');
  await expect(other.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();

  await letTimePass(request, page, 31);
  await expect(lockScreen(page)).toBeVisible();
  await expect(lockScreen(other)).toBeVisible();

  await lockScreen(page).getByRole('button', { name: 'Continue' }).click();
  await expect(lockScreen(page)).toBeHidden();
  // The other tab hears of the unlock and asks the server, which says the session is open.
  await expect(lockScreen(other)).toBeHidden();
  await expect(other.getByRole('heading', { level: 1, name: 'Home' })).toBeVisible();
  noErrors();
  noErrorsThere();
});

test('warns two minutes before the lock, and "Stay signed in" keeps the session open', async ({ page, request }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openShell(page, '/app/incidents');

  // Two minutes before the lock: the warning, in a live region under the header.
  await letTimePass(request, page, 28);
  const warning = page.getByTestId('session-lock-warning');
  await expect(warning).toContainText('Your session will lock in 2 minutes.');
  await warning.getByRole('button', { name: 'Stay signed in' }).click();
  await expect(warning).toBeHidden();

  // The press was activity: the lock moved half an hour on, so three minutes later nothing is covered.
  await letTimePass(request, page, 3);
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await expect(lockScreen(page)).toBeHidden();
  expect((await page.request.get('/api/v1/auth/me')).status()).toBe(200);
  noErrors();
});

test('at the end of the session the page shows sign-in, locked or not', async ({ page, request }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openShell(page, '/app/incidents');
  // Twelve hours and a minute: past the absolute limit (D3), no extension, whatever the lock.
  await letTimePass(request, page, 12 * 60 + 1);
  await expect(page).toHaveURL(/\/app\/sign-in/);
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(lockScreen(page)).toBeHidden();
  noErrors();
});
