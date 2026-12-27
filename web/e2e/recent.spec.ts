// Recently opened records (roadmap 5.1): a new demo visitor's list starts with the burglary and what belongs to it; opening one
// puts it at the top; the panel stays beside the page at a desk and leaves with the record on a phone.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the Recent panel opens a record, which then leads it', async ({ page, isMobile }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const button = page.getByRole('button', { name: 'Recent', exact: true });
  await button.click();
  const panel = page.getByRole(isMobile ? 'dialog' : 'complementary', { name: 'Recent' });
  const rows = panel.locator('[data-recent-link]');
  await expect(rows).toHaveCount(6);
  await expect(rows.first()).toContainText('Incident 26-004512');
  await expect(panel).toContainText('Only you see this list.');

  await rows.filter({ hasText: 'F-150' }).click();
  await expect(page).toHaveURL(/\/app\/vehicles\/[0-9a-f-]{36}/);
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  if (isMobile) {
    await expect(panel).toHaveCount(0);
    await button.click();
  }
  // The page noted itself: today's first, and still one row.
  await expect(rows.first()).toContainText('F-150');
  await expect(rows).toHaveCount(6);
  await page.keyboard.press('Escape');
  if (isMobile) await expect(panel).toHaveCount(0);
  noErrors();
});

test('beside a page the panel takes a column, Escape gives the focus back, and Ctrl K goes back a record', async ({
  page,
  isMobile,
}) => {
  test.skip(isMobile, 'a phone shows the panel as a sheet');
  await page.setViewportSize({ width: 1366, height: 768 });
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const main = page.getByRole('main');
  const before = (await main.boundingBox())!.width;
  await page.getByRole('button', { name: 'Recent', exact: true }).click();
  const panel = page.getByRole('complementary', { name: 'Recent' });
  await panel.getByRole('link', { name: /Incident 26-004512/ }).click();
  await expect(page).toHaveURL(/\/app\/incidents\//);
  const [box, side] = [(await main.boundingBox())!, (await panel.boundingBox())!];
  expect(box.width).toBeLessThan(before);
  expect(box.x + box.width).toBeLessThanOrEqual(side.x + 1);
  // Nothing runs under the panel or off the page.
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

  await panel.getByRole('link', { name: /Carter, Marcus/ }).click();
  await expect(page).toHaveURL(/\/app\/names\//);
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
