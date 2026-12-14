import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('skip link, landmarks and focus after navigation', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // On a fresh load nothing is focused, so the skip link is the first Tab stop.
  await page.keyboard.press('Tab');
  const skip = page.getByRole('link', { name: 'Skip to main content' });
  await expect(skip).toBeFocused();
  await skip.press('Enter');
  await expect(page.getByRole('main')).toBeFocused();
  await expect(page.locator('nav#app-sidebar[aria-label="Primary"]')).toBeAttached();
  // A navigation inside the app moves focus to the new page's heading.
  await page.locator('[role="row"][data-href]').first().click();
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  noErrors();
});

// The sidebar becomes a drawer at 52 rem (832 px) and below (AppFrame.module.css): the phone and the upright tablet.
const DRAWER_MAX_WIDTH = 832;

test('the navigation opens from the Menu button on a narrow screen', async ({ page, viewport }) => {
  test.skip((viewport?.width ?? Infinity) > DRAWER_MAX_WIDTH, 'the drawer shows at 52 rem and below');
  await signInAsVisitor(page);
  const nav = page.getByRole('navigation', { name: 'Primary' });
  await expect(nav).toBeHidden();
  await page.getByRole('button', { name: 'Menu' }).click();
  await expect(nav).toBeVisible();
  await nav.getByRole('link', { name: 'Incidents' }).click();
  await expect(nav).toBeHidden();
});

test('one agency: the header names it, with no agency selector (classic B0, D16)', async ({ page }) => {
  await signInAsVisitor(page);
  const header = page.getByRole('banner');
  // The demo visitor works in one agency: its name, and nothing to choose.
  await expect(header.getByText('Agency', { exact: true })).toBeVisible();
  await expect(header.getByRole('button', { name: /Agency/ })).toHaveCount(0);
  const me = (await (await page.request.get('/api/v1/auth/me')).json()) as {
    agencyName: string | null;
    agencies: unknown[];
  };
  expect(me.agencies).toHaveLength(1);
  await expect(header.getByText(me.agencyName ?? '', { exact: true })).toBeVisible();
});

test('the app page is never cached and carries the security headers', async ({ request }) => {
  const response = await request.get('/app/incidents');
  expect(response.headers()['cache-control']).toContain('no-store');
  expect(
    response.headers()['content-security-policy'] ?? response.headers()['content-security-policy-report-only'],
  ).toBeTruthy();
});
