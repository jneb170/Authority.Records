// Recently opened records (roadmap 5.1) at a desk: a new demo visitor's list starts with the burglary and what belongs to it,
// opening one puts it at the top, and the panel stays beside the page; on a wide screen it stands open from the start. On a phone and a tablet: field-recent.spec.ts.
import { expect, test } from './test';
import { signInAsVisitor, standsStill, watchForErrors } from './helpers';

test('the Recent panel opens a record, which then leads it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const button = page.getByRole('button', { name: 'Recent', exact: true });
  await button.click();
  const panel = page.getByRole('complementary', { name: 'Recent' });
  const rows = panel.locator('[data-recent-link]');
  await expect(rows).toHaveCount(6);
  await expect(rows.first()).toContainText('Incident 26-004512');
  await expect(panel).toContainText('Only you see this list.');

  await rows.filter({ hasText: 'F-150' }).click();
  await expect(page).toHaveURL(/\/app\/vehicles\/[0-9a-f-]{36}/);
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  // The page noted itself: today's first, and still one row.
  await expect(rows.first()).toContainText('F-150');
  await expect(rows).toHaveCount(6);
  noErrors();
});

test('on a computer whose screen can be touched, a finger on the time opens the record, and a mouse takes it off', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  await signInAsVisitor(page);
  await page.getByRole('button', { name: 'Recent', exact: true }).click();
  const panel = page.getByRole('complementary', { name: 'Recent' });
  const rows = panel.locator('[data-recent-link]');
  await expect(rows).toHaveCount(6);
  await standsStill(panel);
  const pickup = rows.filter({ hasText: 'F-150' });
  const box = (await pickup.boundingBox()) ?? { x: 0, y: 0, width: 0, height: 0 };
  // The browser says "hover: hover", as it does where the main pointer is a mouse, and the finger comes all the same.
  const browser = await page.context().newCDPSession(page);
  const time = { x: box.x + box.width - 24, y: box.y + box.height / 2 };
  await browser.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [time] });
  await browser.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  await expect(page).toHaveURL(/\/app\/vehicles\/[0-9a-f-]{36}/);
  await expect(rows.first()).toContainText('F-150');
  await expect(rows).toHaveCount(6);

  await rows.filter({ hasText: 'Carter, Marcus' }).hover();
  await page.getByRole('button', { name: 'Take Carter, Marcus off the list' }).click();
  await expect(rows).toHaveCount(5);
});

test('on a wide screen the panel stands open from the start, and stays shut once it is shut', async ({ page }) => {
  await page.setViewportSize({ width: 1640, height: 900 });
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const panel = page.getByRole('complementary', { name: 'Recent' });
  await expect(panel.locator('[data-recent-link]')).toHaveCount(6);
  // The list beside it keeps its table.
  await expect(page.locator('[data-layout]').first()).toHaveAttribute('data-layout', 'table');
  // It takes nothing from the page: the first Tab is the page's own.
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to Recent' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(panel).toBeFocused();

  await panel.getByRole('button', { name: 'Close Recent' }).click();
  const tab = page.getByRole('button', { name: 'Recent', exact: true });
  await expect(tab).toBeFocused();
  // The tab is the window's right edge, from the header down.
  const box = await tab.boundingBox();
  expect((box?.x ?? 0) + (box?.width ?? 0)).toBeGreaterThanOrEqual(1639);
  expect((box?.y ?? 0) + (box?.height ?? 0)).toBeGreaterThanOrEqual(899);
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await expect(tab).toBeVisible();
  await expect(panel).toHaveCount(0);
  noErrors();
});

for (const hasTouch of [false, true]) {
  test.describe(hasTouch ? 'with a touch screen' : 'with a mouse alone', () => {
    test.use({ hasTouch });

    test('the shut panel leaves the lists their tables in a 1280 px window with a scroll bar', async ({ page }) => {
      await signInAsVisitor(page);
      // What a scroll bar of 17 px leaves of 1280.
      await page.setViewportSize({ width: 1263, height: 800 });
      const tab = page.getByRole('button', { name: 'Recent', exact: true });
      await expect(tab).toBeVisible();
      if (hasTouch) expect((await tab.boundingBox())?.width).toBeGreaterThanOrEqual(43);
      for (const list of ['incidents', 'arrests', 'citations', 'names']) {
        await page.goto(`/app/${list}`);
        await expect(page.locator('[data-layout]').first(), list).toHaveAttribute('data-layout', 'table');
      }
    });

    test('the tab covers no control of the calls, whose filters are the widest', async ({ page }) => {
      await signInAsVisitor(page);
      await page.goto('/app/calls');
      const search = page.getByRole('search').getByRole('button', { name: 'Search', exact: true });
      for (const width of [1080, 1110, 1135, 1165, 1200]) {
        await page.setViewportSize({ width, height: 800 });
        const room = async () => {
          const button = await search.boundingBox();
          const tab = await page.locator('#recent-button').boundingBox();
          return (tab?.x ?? 0) - (button?.x ?? 0) - (button?.width ?? 0);
        };
        await expect.poll(room, { message: `at ${width} px` }).toBeGreaterThanOrEqual(8);
      }
    });
  });
}

test('a list beside the panel is laid out for the room it has, with nothing under the panel', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/incidents');
  const filters = page.getByRole('main').getByRole('button', { name: 'Search', exact: true });
  await expect(filters).toBeVisible();
  await page.setViewportSize({ width: 1366, height: 768 });
  await page.getByRole('button', { name: 'Recent', exact: true }).click();
  const panel = page.getByRole('complementary', { name: 'Recent' });
  await expect(panel).toBeVisible();
  // The narrowest window with room for the panel, two laptops, and a desk.
  for (const width of [1217, 1280, 1366, 1440]) {
    await page.setViewportSize({ width, height: 768 });
    const past = () =>
      page.evaluate(() => {
        const edge = document.getElementById('recent-panel')?.getBoundingClientRect().left ?? 0;
        return [...document.querySelectorAll('main :is(a, button, input, select, [role="button"])')]
          .filter((el) => !el.closest('[aria-hidden="true"], .sr-only') && el.getBoundingClientRect().right > edge + 1)
          .map((el) => el.outerHTML.slice(0, 80));
      });
    await expect.poll(past, { message: `at ${width} px` }).toEqual([]);
  }
});

test('beside a page the panel takes a column, Escape gives the focus back, and Ctrl K goes back a record', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const main = page.getByRole('main');
  const before = await main.boundingBox();
  await page.getByRole('button', { name: 'Recent', exact: true }).click();
  const panel = page.getByRole('complementary', { name: 'Recent' });
  await panel.getByRole('link', { name: /Incident 26-004512/ }).click();
  await expect(page).toHaveURL(/\/app\/incidents\//);
  const box = await main.boundingBox();
  const side = await panel.boundingBox();
  expect(box?.width).toBeLessThan(before?.width ?? 0);
  expect((box?.x ?? 0) + (box?.width ?? 0)).toBeLessThanOrEqual((side?.x ?? 0) + 1);
  // Nothing runs under the panel or off the page.
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

  await panel.getByRole('link', { name: /Carter, Marcus/ }).click();
  await expect(page).toHaveURL(/\/app\/names\//);
  // The page takes the focus as it opens; only then is it the panel's again.
  await expect(page.getByRole('heading', { level: 1, name: /Carter, Marcus/ })).toBeFocused();
  await panel.getByRole('link', { name: /Carter, Marcus/ }).focus();
  await page.keyboard.press('Escape');
  await expect(panel).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Recent', exact: true })).toBeFocused();

  await page.keyboard.press('Control+K');
  await expect(page.getByRole('option', { selected: true })).toContainText('Incident 26-004512');
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/\/app\/incidents\//);
  noErrors();
});
