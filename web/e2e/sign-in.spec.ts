import { expect, test } from '@playwright/test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('a signed-out visit goes to sign-in and comes back to the page asked for', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await page.goto('/app/incidents?sort=incident&desc=false');
  await expect(page).toHaveURL(/\/app\/sign-in\?returnTo=/);
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeFocused();
  await page.getByRole('button', { name: 'Explore the live demo' }).click();
  await expect(page).toHaveURL(/\/app\/incidents\?.*sort=incident/);
  await expect(page.getByRole('columnheader', { name: /Incident #/ })).toHaveAttribute('aria-sort', 'ascending');
  noErrors();
});

test('a wrong password stays on the form with one message for every failure', async ({ page }) => {
  await page.goto('/app/sign-in');
  await page.getByRole('textbox', { name: /Email/ }).fill(`nobody-${Date.now()}@example.invalid`);
  await page.getByLabel(/Password/).fill('not-the-password');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('alert')).toContainText(/Sign-in failed/);
  await expect(page).toHaveURL(/\/app\/sign-in/);
});

test('an account that must enrol a second factor is sent to set it up, with no session', async ({ page }) => {
  // The local admin has no authenticator on a fresh database (scripts/run-local-demo.sh --fresh).
  await page.goto('/app/sign-in');
  await page.getByRole('textbox', { name: /Email/ }).fill('admin@demo.authorityrecords.dev');
  await page.getByLabel(/Password/).fill(process.env.DEMO_ADMIN_PASSWORD ?? 'Local-Admin-1!');
  await page.getByRole('button', { name: 'Sign in' }).click();
  const setUp = page.getByRole('link', { name: 'Set up two-step sign-in' });
  // An admin who already enrolled (a reused database) gets the code step instead; both are correct.
  await expect(setUp.or(page.getByRole('heading', { name: 'Two-step sign-in', exact: true }))).toBeVisible();
  if (await setUp.isVisible()) {
    await expect(setUp).toHaveAttribute('href', '/account/login?returnUrl=%2Fapp%2F');
    expect((await page.request.get('/api/v1/auth/me')).status()).toBe(401);
  }
});

test('the demo visitor signs in, and signing out in one tab signs out the other', async ({ page, context }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const other = await context.newPage();
  await other.goto('/app/incidents');
  await expect(other.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(other.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(other.getByRole('grid')).toHaveCount(0);
  noErrors();
});

test('an ended session returns to sign-in on the next request, keeping where the user was', async ({
  page,
  context,
}) => {
  await signInAsVisitor(page);
  await context.clearCookies();
  await page.getByRole('columnheader', { name: /Incident #/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expect(page).toHaveURL(/returnTo=%2Fapp%2Fincidents/);
});
