// The user's own theme and density (roadmap 3.11 PR 8, D26 and D27): a choice is kept as the user's default for a device
// where they chose nothing, a choice made on a device comes first there, and "Only on this device" keeps it there.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

const display = (page: Page) => page.getByRole('group', { name: 'Display' });
const root = (page: Page) => page.locator('html');

async function choose(page: Page, field: 'Theme' | 'Density', option: string) {
  await display(page)
    .getByRole('button', { name: new RegExp(field) })
    .click();
  await page.getByRole('option', { name: option, exact: true }).click();
}

/** This browser as it would be on another device: signed in as the same user, with nothing chosen or kept on it. */
async function asANewDevice(page: Page) {
  await page.evaluate(() => {
    for (const key of ['ar.theme', 'ar.theme.default', 'ar.density', 'ar.density.default'])
      localStorage.removeItem(key);
  });
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
}

test('a theme and density follow the user to a new device, where a choice comes first', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await page.emulateMedia({ colorScheme: 'light' });
  await signInAsVisitor(page);
  const mine = (await (await page.request.get('/api/v1/me/settings')).json()) as { canSave: boolean };

  const saved = () => page.waitForResponse((r) => r.url().endsWith('/me/settings') && r.request().method() === 'PUT');
  if (!mine.canSave) {
    // Past the demo's hourly cap of visitor accounts, sign-ins share one, which keeps nothing (the run-demo skill).
    await expect(display(page).getByText(/This demo account is shared/)).toBeVisible();
    await choose(page, 'Theme', 'Dark');
    await expect(root(page)).toHaveAttribute('data-theme', 'dark');
    await asANewDevice(page);
    await expect(root(page)).toHaveAttribute('data-theme', 'light');
    noErrors();
    return;
  }

  let answer = saved();
  await choose(page, 'Theme', 'Dark');
  await expect(root(page)).toHaveAttribute('data-theme', 'dark');
  expect((await answer).status()).toBe(200);
  answer = saved();
  await choose(page, 'Density', 'Compact');
  await expect(root(page)).toHaveAttribute('data-density', 'compact');
  expect((await answer).status()).toBe(200);

  await asANewDevice(page);
  await expect(root(page)).toHaveAttribute('data-theme', 'dark');
  await expect(root(page)).toHaveAttribute('data-density', 'compact');
  await expect(display(page).getByRole('button', { name: /Theme/ })).toContainText('Dark');

  // Chosen for this device alone: in use here, and still not the user's default.
  // A React Aria checkbox: Space on the box, as from the keyboard.
  const onlyHere = display(page).getByRole('checkbox', { name: 'Only on this device' });
  await onlyHere.focus();
  await page.keyboard.press('Space');
  await expect(onlyHere).toBeChecked();
  await choose(page, 'Theme', 'Light');
  await expect(root(page)).toHaveAttribute('data-theme', 'light');
  await page.reload();
  await expect(display(page).getByRole('button', { name: /Theme/ })).toContainText('Light');
  await expect(root(page)).toHaveAttribute('data-theme', 'light');

  await asANewDevice(page);
  await expect(root(page)).toHaveAttribute('data-theme', 'dark');
  noErrors();
});
