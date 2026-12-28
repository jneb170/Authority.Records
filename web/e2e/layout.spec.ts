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

  // Opening it puts the focus on its first control, the heading that folds the first group; the page behind is inert; Escape closes it and focus is back on Menu.
  await menu.click();
  const drawer = page.getByRole('dialog', { name: 'Menu' });
  const nav = drawer.getByRole('navigation', { name: 'Primary' });
  await expect(nav.getByRole('button').first()).toBeFocused();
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
  await nav.getByRole('button', { name: 'Indexes' }).click();
  await nav.getByRole('link', { name: 'Locations' }).click();
  await expect(drawer).toHaveCount(0);
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeFocused();
  noErrors();
});

test('a tall dialog fits a short screen, scrolls and keeps its buttons in view, a sheet on a phone (D13, R4)', async ({
  page,
  viewport,
}) => {
  await signInAsVisitor(page);
  // The incident's Add a vehicle dialog (a FormDialog with about ten fields) opens without the report's lock.
  await page.goto('/app/incidents?q=26-004595');
  await page.locator('[role="row"][data-href]').first().click();
  const width = viewport?.width ?? 1280;
  const height = 320;
  await page.setViewportSize({ width, height });
  await page.getByRole('button', { name: 'Add a vehicle' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add a vehicle to the report' });
  const add = dialog.getByRole('button', { name: 'Add to report' });
  await expect(add).toBeVisible();

  const box = await dialog.boundingBox();
  if (!box) throw new Error('the dialog has no box');
  expect(box.y).toBeGreaterThanOrEqual(0);
  expect(box.y + box.height).toBeLessThanOrEqual(height + 1);
  // Taller than the screen, so the box scrolls, and its buttons are in view at the top, beside a focused field and at
  // the end.
  expect(await dialog.evaluate((el) => el.scrollHeight > el.clientHeight + 1)).toBe(true);
  await expect(add).toBeInViewport({ ratio: 1 });
  const driver = dialog.getByLabel('Driver', { exact: true });
  await driver.focus();
  await expect(add).toBeInViewport({ ratio: 1 });
  // The focused field is not under the stuck button row. (Chromium scrolls a focused control to the middle of its
  // scroller, so this does not test the box's scroll-padding-bottom, a floor for other browsers.)
  const field = await driver.boundingBox();
  const row = await add.boundingBox();
  if (!field || !row) throw new Error('no box');
  expect(field.y + field.height).toBeLessThanOrEqual(row.y);
  await dialog.evaluate((el) => (el.scrollTop = el.scrollHeight));
  await expect(add).toBeInViewport({ ratio: 1 });
  if (width <= 640) {
    // A sheet: the full width, on the bottom edge.
    expect(Math.abs(box.x)).toBeLessThanOrEqual(1);
    expect(Math.abs(box.width - width)).toBeLessThanOrEqual(1);
    expect(Math.abs(box.y + box.height - height)).toBeLessThanOrEqual(1);
  }
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).toHaveCount(0);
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

// A list fits its own width (roadmap 1.23 D16): the table when it has room for its columns, the cards when it has not,
// and in either every column's value is on the screen; nothing is cut off past an edge or scrolls sideways.
test('a list shows every column within the screen, as a table on the desktop and cards on a phone (D16)', async ({
  page,
  viewport,
}, testInfo) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents');
  const list = page.locator('[data-layout]').first();
  const firstRow = list.locator('[role="row"][data-href]').first();
  await expect(firstRow).toBeVisible();
  const layout = await list.getAttribute('data-layout');
  if (testInfo.project.name === 'desktop') expect(layout).toBe('table');
  if (testInfo.project.name === 'phone') expect(layout).toBe('cards');

  const width = viewport?.width ?? 1280;
  const cells = firstRow.locator('[role="gridcell"], [role="rowheader"]');
  const count = await cells.count();
  expect(count).toBeGreaterThan(5);
  for (let i = 0; i < count; i++) {
    const cell = cells.nth(i);
    await expect(cell).toBeVisible();
    const box = await cell.boundingBox();
    if (!box) throw new Error(`cell ${i} has no box`);
    expect(box.x).toBeGreaterThanOrEqual(0);
    expect(box.x + box.width).toBeLessThanOrEqual(width + 1);
    // Every value is shown: as a table cell under its header, or on a card beside a visible label.
    if (layout === 'cards' && (await cell.locator('[class*="cellLabel"]').count()) > 0)
      await expect(cell.locator('[class*="cellLabel"]')).toBeVisible();
  }
  // The table is never wider than its list, and the page never scrolls sideways.
  expect(await list.evaluate((el) => el.scrollWidth <= el.clientWidth + 1)).toBe(true);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  noErrors();
});

test('a finished report says who, what, when and where on the first screen of a laptop (roadmap 4.13)', async ({
  page,
  viewport,
}) => {
  test.skip(viewport?.width !== 1366, 'measured at the laptop profile, 1366 by 768');
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The seeded burglary: approved, with an arrest, and its victim a business that only the NIBRS part has.
  await page.goto('/app/incidents/by-number/10000');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('26-004512');
  const cells = page.locator('[data-record-summary]');
  await expect(cells).toContainText('Cottonbell Pharmacy');
  await expect(cells).toContainText('Arrested: Carter, Marcus James');
  await expect(cells.locator('[aria-busy]')).toHaveCount(0);
  // The approval, which comes with a read of its own, has nothing left to do, so it stands below them.
  const approval = page.getByRole('heading', { name: /^Supervisor review: Approved/ });
  await expect(approval).toBeVisible();
  expect(await page.evaluate(() => window.scrollY)).toBe(0);
  const box = await cells.boundingBox();
  const bar = await page.locator('#main-actions').boundingBox();
  const below = await approval.boundingBox();
  if (!box || !bar || !below) throw new Error('the cells, the bar and the approval are on the page');
  expect(box.y + box.height).toBeLessThanOrEqual(bar.y);
  expect(below.y).toBeGreaterThanOrEqual(box.y + box.height);
  noErrors();
});

// The other records with the header: the first of each list, whichever the seeded demo has.
// Vehicles and property leave out what their pages do not know (where, and who when no agency reports an item stolen).
const all = ['Who', 'What', 'When', 'Where'];
for (const [record, list, says] of [
  ['arrest', 'arrests', all],
  ['citation', 'citations', all],
  ['field contact', 'field-contacts', all],
  ['case', 'cases', all],
  ['name', 'names', all],
  ['vehicle', 'vehicles', ['Who', 'What', 'When']],
  ['property item', 'property', ['What', 'When']],
] as const)
  test(`a ${record} says ${says.join(', ').toLowerCase()} on the first screen of a laptop (roadmap 4.13)`, async ({
    page,
    viewport,
  }) => {
    test.skip(viewport?.width !== 1366, 'measured at the laptop profile, 1366 by 768');
    const noErrors = watchForErrors(page);
    await signInAsVisitor(page);
    const id = await page.evaluate(async (from) => {
      const page1 = (await (await fetch(`/api/v1/${from}`)).json()) as { items: { id: string }[] };
      return page1.items[0]?.id;
    }, list);
    expect(id).toBeTruthy();
    await page.goto(`/app/${list}/${id}`);
    const cells = page.locator('[data-record-summary]');
    await expect(cells.getByRole('term')).toHaveText([...says]);
    await expect(cells.locator('[aria-busy]')).toHaveCount(0);
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
    const box = await cells.boundingBox();
    if (!box) throw new Error('the cells are on the page');
    // An arrest and a citation have a bar of actions at the bottom; a field contact's and a case's is empty.
    const bar = await page.locator('#main-actions').boundingBox();
    expect(box.y + box.height).toBeLessThanOrEqual(bar?.y ?? viewport?.height ?? 0);
    noErrors();
  });
