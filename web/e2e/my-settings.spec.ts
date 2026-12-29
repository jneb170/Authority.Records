// The user's own settings (roadmap 3.11, D25 to D30). In the menu (PR 8): a theme or density is kept as the user's default for
// a device where they chose nothing, a choice made on a device comes first there, and "Only on this device" keeps it there.
// On My settings (PR 9a): the default itself, the way back to it on this device, and the user's keyboard shortcuts.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

const display = (page: Page) => page.getByRole('group', { name: 'Display' });
/** The theme and density are the menu's last fold, and start folded. */
const openDisplay = (page: Page) => page.getByRole('button', { name: 'Display', exact: true }).click();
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
  await openDisplay(page);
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

/** Whether this visitor has an account of their own: past the demo's hourly cap, sign-ins share one, which keeps nothing. */
const keepsSettings = async (page: Page) =>
  ((await (await page.request.get('/api/v1/me/settings')).json()) as { canSave: boolean }).canSave;

test('My settings sets the default without touching this device, and brings the device back to it', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await page.emulateMedia({ colorScheme: 'light' });
  await signInAsVisitor(page);
  test.skip(!(await keepsSettings(page)), 'The shared demo account keeps no settings.');
  await openDisplay(page);
  await choose(page, 'Theme', 'Light');

  await page.getByRole('link', { name: 'My settings' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'My settings' })).toBeVisible();
  await expect(page).toHaveTitle('My settings — Authority Records');
  const theme = page.getByRole('main').getByRole('group', { name: 'Theme' });
  await theme.getByRole('button', { name: /Default theme/ }).click();
  await page.getByRole('option', { name: 'Dark', exact: true }).click();
  await expect(theme).toContainText('Your default theme is saved.');
  await expect(theme).toContainText('You chose Light on this device, so it is used here and not your default, Dark.');
  await expect(root(page)).toHaveAttribute('data-theme', 'light');

  await theme.getByRole('button', { name: 'Use my default on this device' }).click();
  await expect(root(page)).toHaveAttribute('data-theme', 'dark');
  await expect(theme).toBeFocused();
  await page.reload();
  await expect(root(page)).toHaveAttribute('data-theme', 'dark');
  await expect(theme).toContainText('This device uses your default.');
  noErrors();
});

test('a shortcut of the user’s own is refused where it cannot work, and pressed where it can', async ({ page }) => {
  const noErrors = watchForErrors(page, [400]);
  await signInAsVisitor(page);
  test.skip(!(await keepsSettings(page)), 'The shared demo account keeps no settings.');
  // The address the shortcuts had when they were a page of their own.
  await page.goto('/app/settings/shortcuts');
  await expect(page).toHaveURL(/\/app\/settings$/);

  const create = page.getByRole('textbox', { name: 'New', exact: true });
  await expect(page.getByText('Standard shortcut: Alt N')).toBeVisible();
  await create.fill('alt+s');
  await page.keyboard.press('Enter');
  await expect(page.getByText('Alt+S is already used for Save. Choose another shortcut.')).toBeVisible();
  await expect(create).toBeFocused();
  await create.fill('alt+m');
  await page.keyboard.press('Enter');
  await expect(page.getByText('Your shortcuts are saved.')).toBeVisible();
  await expect(create).toHaveValue('Alt+M');

  await page.getByRole('link', { name: 'Incidents', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await page.keyboard.press('Alt+n');
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await page.keyboard.press('Alt+m');
  await expect(page).toHaveURL(/\/app\/incidents\/start/);

  await page.goto('/app/settings');
  await page.getByRole('button', { name: 'Reset all shortcuts' }).click();
  await expect(page.getByText('Your shortcuts are reset.')).toBeVisible();
  await expect(create).toHaveValue('');
  noErrors();
});

test('a list shows the columns the user kept and starts with their filter, until they show everything', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const mine = (await (await page.request.get('/api/v1/me/settings')).json()) as { canSave: boolean };
  await page.goto('/app/settings');
  const lists = page.getByRole('region', { name: 'Lists' });
  const incidents = lists.getByRole('listitem').filter({ hasText: /^Incidents/ });
  const change = incidents.getByRole('button', { name: 'Change the Incidents list' });
  if (!mine.canSave) {
    // Past the demo's hourly cap of visitor accounts, sign-ins share one, which keeps nothing (the run-demo skill).
    await expect(change).toBeDisabled();
    noErrors();
    return;
  }

  await change.click();
  const dialog = page.getByRole('dialog', { name: 'Your Incidents list' });
  const lock = dialog.getByRole('checkbox', { name: 'Lock' });
  await lock.focus();
  await page.keyboard.press('Space');
  await expect(lock).not.toBeChecked();
  await dialog.getByRole('button', { name: /Start with/ }).click();
  await page.getByRole('option', { name: 'Open', exact: true }).click();
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(incidents).toContainText('Without Lock. Starts with: Open');
  await expect(change).toBeFocused();

  const menu = page.getByRole('navigation').getByRole('link', { name: 'Incidents', exact: true });
  const note = page.getByTestId('starting-filter');
  const headers = page.getByRole('columnheader');
  await menu.click();
  await expect(page).toHaveURL(/\/app\/incidents\?.*status=Open/);
  await expect(note).toContainText('Showing your starting filter: Open.');
  await expect(headers.filter({ hasText: 'Officer' })).toBeVisible();
  await expect(headers.filter({ hasText: 'Lock' })).toHaveCount(0);

  // Everything, and it stays so through a sort, a reload, and Back from a report.
  await note.getByRole('link', { name: 'Show every current report' }).click();
  await expect(page).toHaveURL(/everything=true/);
  await expect(note).toHaveCount(0);
  await expect(page).not.toHaveURL(/status=/);
  await headers.filter({ hasText: 'Incident #' }).click();
  await expect(page).toHaveURL(/sort=/);
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await expect(note).toHaveCount(0);
  await page.getByRole('row').nth(1).click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await page.goBack();
  await expect(page).toHaveURL(/everything=true/);

  // The form's own Clear does the same, and the menu starts over with the filter.
  await menu.click();
  await expect(page).toHaveURL(/status=Open/);
  await page.getByRole('search', { name: 'Filter incidents' }).getByRole('button', { name: 'Clear' }).click();
  await expect(page).toHaveURL(/everything=true/);
  await expect(note).toHaveCount(0);

  await page.goto('/app/settings');
  await incidents.getByRole('button', { name: 'Use the standard list for Incidents' }).click();
  await expect(lists.getByRole('status')).toHaveText('Incidents is the standard list again.');
  await expect(incidents).toContainText('Every column');
  await menu.click();
  await expect(page.getByRole('heading', { level: 1, name: 'Incidents' })).toBeVisible();
  await expect(page).not.toHaveURL(/status=/);
  await expect(headers.filter({ hasText: 'Lock' })).toBeVisible();
  noErrors();
});
