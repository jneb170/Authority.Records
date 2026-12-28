// Recently opened records (roadmap 5.1) on a phone and a tablet held upright: the panel comes in from the right, and leaves
// the screen to the record that is tapped. At a desk: recent.spec.ts.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('the Recent panel comes in from the right, and a tapped record takes its place', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const button = page.getByRole('button', { name: 'Recent', exact: true });
  await button.tap();
  const panel = page.getByRole('dialog', { name: 'Recent' });
  const rows = panel.locator('[data-recent-link]');
  await expect(rows).toHaveCount(6);
  const { width, height } = page.viewportSize() ?? { width: 0, height: 0 };
  // Once it has come in: to the right edge, the whole height, with a strip of the page a finger can press beside it.
  await expect
    .poll(async () => {
      const box = await panel.boundingBox();
      return box && [box.x + box.width, box.y, box.height];
    })
    .toEqual([width, 0, height]);
  expect((await panel.boundingBox())?.x).toBeGreaterThanOrEqual(44);
  await page.touchscreen.tap(20, height / 2);
  await expect(panel).toHaveCount(0);
  await expect(page).toHaveURL(/\/app\/incidents$/);
  await button.tap();

  await rows.filter({ hasText: 'F-150' }).tap();
  await expect(page).toHaveURL(/\/app\/vehicles\/[0-9a-f-]{36}/);
  await expect(panel).toHaveCount(0);
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();

  // The vehicle leads the list, still as one row.
  await button.tap();
  await expect(rows.first()).toContainText('F-150');
  await expect(rows).toHaveCount(6);
  await panel.getByRole('button', { name: 'Close' }).tap();
  await expect(panel).toHaveCount(0);
  noErrors();
});

test('"Use" puts a recent person in the form behind the sheet, with Undo within reach', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/arrests/new');
  await page.getByRole('button', { name: 'Recent', exact: true }).tap();
  const panel = page.getByRole('dialog', { name: 'Recent' });
  await panel.getByRole('button', { name: 'Use Carter, Marcus' }).tap();
  await expect(panel).toHaveCount(0);
  const arrestee = page.getByRole('region', { name: /^Arrestee/ });
  await expect(arrestee).toContainText('Carter, Marcus');
  await expect(arrestee).toBeInViewport();
  const bar = page.locator('#main-actions');
  await expect(bar).toContainText('Carter, Marcus James is the arrestee.');
  // Nothing to drag with a finger: the row is pressed.
  await page.getByRole('button', { name: 'Recent', exact: true }).tap();
  await expect(panel.getByRole('button', { name: /^Drag / })).toHaveCount(0);
  await panel.getByRole('button', { name: 'Close' }).tap();
  await bar.getByRole('button', { name: 'Undo' }).tap();
  await expect(arrestee).not.toContainText('Carter, Marcus');
  noErrors();
});
