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
