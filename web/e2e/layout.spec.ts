import { expect, test } from '@playwright/test';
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

test('the navigation opens from the Menu button on a phone', async ({ page, isMobile }) => {
  test.skip(!isMobile, 'phone only');
  await signInAsVisitor(page);
  const nav = page.getByRole('navigation', { name: 'Primary' });
  await expect(nav).toBeHidden();
  await page.getByRole('button', { name: 'Menu' }).click();
  await expect(nav).toBeVisible();
  await nav.getByRole('link', { name: 'Incidents' }).click();
  await expect(nav).toBeHidden();
});

test('the app page is never cached and carries the security headers', async ({ request }) => {
  const response = await request.get('/app/incidents');
  expect(response.headers()['cache-control']).toContain('no-store');
  expect(
    response.headers()['content-security-policy'] ?? response.headers()['content-security-policy-report-only'],
  ).toBeTruthy();
});
