// The command palette (roadmap 2.5): Ctrl+K opens it from any screen; it jumps to a screen and opens a record by number.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('Ctrl+K jumps to a screen and opens an incident by its number, by keyboard alone', async ({ page, isMobile }) => {
  test.skip(isMobile, 'a keyboard shortcut');
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.keyboard.press('Control+K');
  const box = page.getByRole('combobox', { name: /Go to a screen/ });
  await expect(box).toBeFocused();
  await box.fill('arrests');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Arrests' })).toBeVisible();

  await page.keyboard.press('Control+K');
  await page.getByRole('combobox').fill('10000');
  await expect(page.getByRole('option', { name: /Open incident ID 10000/ })).toBeVisible();
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.getByRole('heading', { level: 1 })).not.toHaveText(/not found/i);

  await page.keyboard.press('Control+K');
  await expect(page.getByRole('combobox')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('combobox')).toHaveCount(0);
  noErrors();
});

test('the "Go to" box drops down in its own place, over a page that stays as it was', async ({ page, isMobile }) => {
  test.skip(isMobile, 'on a phone the header has its icon alone, and it opens at the top edge');
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const box = page.getByRole('button', { name: /^Go to a record or screen/ });
  const closed = await box.boundingBox();
  await box.click();
  const field = page.getByRole('combobox', { name: /Go to a screen/ });
  await expect(field).toBeFocused();
  const opened = await field.boundingBox();
  expect(Math.abs((opened?.y ?? 0) - (closed?.y ?? 99))).toBeLessThanOrEqual(2);
  const middle = (b: typeof closed) => (b?.x ?? 0) + (b?.width ?? 0) / 2;
  expect(Math.abs(middle(opened) - middle(closed))).toBeLessThanOrEqual(2);
  expect(opened?.width).toBeGreaterThanOrEqual((closed?.width ?? 0) - 2);
  // A press beside it closes it.
  await page.mouse.click(400, 780);
  await expect(field).toHaveCount(0);
  await expect(box).toBeFocused();
  noErrors();
});

test('the open "Go to" stays on its box when the window grows past the width where the menu comes back', async ({
  page,
  isMobile,
}) => {
  test.skip(isMobile, 'a phone has the icon alone');
  await signInAsVisitor(page);
  await page.setViewportSize({ width: 700, height: 800 });
  await page.keyboard.press('Control+K');
  const field = page.getByRole('combobox', { name: /Go to a screen/ });
  await expect(field).toBeVisible();
  await page.setViewportSize({ width: 1100, height: 800 });
  const off = async () => {
    // Hidden from the tree while the dialog is open, so not by its role.
    const box = await page.locator('header button', { hasText: 'Go to a record or screen' }).boundingBox();
    const over = await field.boundingBox();
    const middle = (b: typeof box) => (b?.x ?? 0) + (b?.width ?? 0) / 2;
    return Math.abs(middle(box) - middle(over));
  };
  await expect.poll(off).toBeLessThanOrEqual(2);
});

test('the open "Go to" ends above an on-screen keyboard on a phone held sideways', async ({ page }) => {
  // The keyboard leaves 190 of the window's 390 px.
  await page.addInitScript(() => {
    if (window.visualViewport) Object.defineProperty(window.visualViewport, 'height', { get: () => 190 });
  });
  await signInAsVisitor(page);
  await page.setViewportSize({ width: 844, height: 390 });
  await page.keyboard.press('Control+K');
  await expect(page.getByRole('option').first()).toBeVisible();
  const palette = await page.getByRole('dialog', { name: 'Go to' }).boundingBox();
  expect((palette?.y ?? 0) + (palette?.height ?? 999)).toBeLessThanOrEqual(190);
});
