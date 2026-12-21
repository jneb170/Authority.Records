import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('skip link, landmarks and focus after navigation', async ({ page, viewport }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // On a fresh load nothing is focused, so the skip link is the first Tab stop.
  await page.keyboard.press('Tab');
  const skip = page.getByRole('link', { name: 'Skip to main content' });
  await expect(skip).toBeFocused();
  await skip.press('Enter');
  await expect(page.getByRole('main')).toBeFocused();
  // The sidebar above 52 rem; at 52 rem and below the navigation is in the drawer, behind the Menu button.
  if (narrow(viewport)) await expect(page.getByRole('button', { name: 'Menu' })).toBeVisible();
  else await expect(page.locator('nav#app-sidebar[aria-label="Primary"]')).toBeAttached();
  // A navigation inside the app moves focus to the new page's heading.
  await page.locator('[role="row"][data-href]').first().click();
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  noErrors();
});

// The sidebar becomes a modal drawer at 52 rem (832 px) and below (roadmap 1.23 D12): the phone and the upright tablet.
const DRAWER_MAX_WIDTH = 832;
const narrow = (viewport: { width: number } | null) => (viewport?.width ?? Infinity) <= DRAWER_MAX_WIDTH;

test('the navigation is a modal drawer on a narrow screen (D12)', async ({ page, viewport }) => {
  test.skip(!narrow(viewport), 'the drawer shows at 52 rem and below');
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const menu = page.getByRole('button', { name: 'Menu' });
  await expect(page.getByRole('navigation', { name: 'Primary' })).toHaveCount(0);

  // Opening it puts the focus on its first link; the page behind is inert; Escape closes it and focus is back on Menu.
  await menu.click();
  const drawer = page.getByRole('dialog', { name: 'Menu' });
  const nav = drawer.getByRole('navigation', { name: 'Primary' });
  await expect(nav.getByRole('link').first()).toBeFocused();
  expect(await page.locator('#main-content').evaluate((main) => main.closest('[inert]') !== null)).toBe(true);
  // It covers the header: the Menu button is under it, and the drawer's own button closes it.
  await expect(drawer.getByRole('button', { name: 'Close menu' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(drawer).toHaveCount(0);
  await expect(menu).toBeFocused();
  expect(await page.locator('#main-content').evaluate((main) => main.closest('[inert]') !== null)).toBe(false);

  // The Close button closes it the same way.
  await menu.click();
  await drawer.getByRole('button', { name: 'Close menu' }).click();
  await expect(drawer).toHaveCount(0);
  await expect(menu).toBeFocused();

  // A followed link closes it, and the new page's heading takes the focus, as after any navigation.
  await menu.click();
  await nav.getByRole('link', { name: 'Locations' }).click();
  await expect(drawer).toHaveCount(0);
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeFocused();
  noErrors();
});

test('a dialog fits a short screen with its buttons in view, and is a sheet on a phone (D13, R4)', async ({
  page,
  viewport,
}, testInfo) => {
  await signInAsVisitor(page);
  await page.goto('/app/locations');
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeVisible();
  // A location nobody has locked, a different one per project, as the projects may run side by side.
  const which = ['desktop', 'phone', 'tablet', 'laptop'].indexOf(testInfo.project.name) + 6;
  await page.locator('[role="row"][data-href]').filter({ hasText: 'Not locked' }).nth(which).click();
  await page.getByRole('button', { name: /^Modify/ }).click();
  await page.getByRole('textbox', { name: /Common place name/ }).fill('A change I have not saved');

  const width = viewport?.width ?? 1280;
  await page.setViewportSize({ width, height: 320 });
  await page.getByRole('button', { name: /^Release/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Discard your changes?' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  const box = await dialog.boundingBox();
  if (!box) throw new Error('the dialog has no box');
  expect(box.y).toBeGreaterThanOrEqual(0);
  expect(box.y + box.height).toBeLessThanOrEqual(320 + 1);
  await expect(dialog.getByRole('button', { name: 'Discard and release' })).toBeInViewport({ ratio: 1 });
  if (width <= 640) {
    // A sheet: the full width, on the bottom edge.
    expect(Math.abs(box.x)).toBeLessThanOrEqual(1);
    expect(Math.abs(box.width - width)).toBeLessThanOrEqual(1);
    expect(Math.abs(box.y + box.height - 320)).toBeLessThanOrEqual(1);
  }
  await dialog.getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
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
