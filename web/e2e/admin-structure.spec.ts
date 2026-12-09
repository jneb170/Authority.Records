// The structure screens (roadmap 1.3R, PR 2a) against the real host, as the demo administrator: demo visitors are
// Supervisors, who do not hold admin.org (owner, 7 December 2026, Q9). Units are deactivated, never deleted, so each test
// adds its own, named with a stamp, and puts the structure back by deactivating them. The unit's default restriction
// needs record.restrict as well, which the default Admin role does not hold: Vitest covers it (UnitsScreen.test.tsx).
// PR 2b adds personnel, a person's assignments and modules.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsAdmin, watchForErrors } from './helpers';

const tree = (page: Page) => page.getByRole('list', { name: 'Units' });
/** The tree's top level: the list items directly in the tree's own list. */
const topLevel = (page: Page) => tree(page).locator(':scope > li');

async function addUnit(page: Page, name: string) {
  await page.getByRole('button', { name: 'New unit' }).click();
  const dialog = page.getByRole('dialog', { name: 'New unit' });
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`${name} is added.`)).toBeVisible();
  // The new unit is selected: its panel is open.
  await expect(page.getByRole('heading', { level: 2, name })).toBeVisible();
}

async function moveUnder(page: Page, name: string, under: string) {
  await page.getByRole('button', { name: 'Move', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: `Move "${name}"` });
  await dialog.getByRole('button', { name: /Under/ }).click();
  await page.getByRole('option', { name: under, exact: true }).click();
  await dialog.getByRole('button', { name: 'Move', exact: true }).click();
  await expect(page.getByText(`${name} is moved, with the units beneath it.`)).toBeVisible();
}

async function deactivate(page: Page, name: string) {
  await tree(page).getByRole('link', { name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 2, name })).toBeVisible();
  await page.getByRole('button', { name: 'Deactivate' }).click();
  await expect(page.getByText(`${name} is deactivated`)).toBeVisible();
}

test('the administrator adds a unit under another, moves it, and deactivates both again', async ({ page }) => {
  // 422: the refusal to deactivate a unit with an active unit beneath it, provoked on purpose.
  const noErrors = watchForErrors(page, [422]);
  await signInAsAdmin(page);
  const stamp = Date.now();
  const force = `Task force ${stamp}`;
  const squad = `Squad ${stamp}`;

  await page.goto('/app/admin/units');
  await expect(page.getByRole('heading', { level: 1, name: 'Units' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Access by unit' })).toBeVisible();

  // A unit at the top, then one under it: the selected unit is the new one's parent.
  await addUnit(page, force);
  await addUnit(page, squad);
  const forceItem = topLevel(page).filter({ has: page.getByRole('link', { name: force, exact: true }) });
  await expect(forceItem.getByRole('list').getByRole('link', { name: squad, exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: squad, exact: true })).toHaveAttribute('aria-current', 'page');

  // Moved to the top, then back under the task force.
  await moveUnder(page, squad, 'The top of the structure');
  await expect(topLevel(page).filter({ has: page.getByRole('link', { name: squad, exact: true }) })).toHaveCount(1);
  await moveUnder(page, squad, force);
  await expect(forceItem.getByRole('list').getByRole('link', { name: squad, exact: true })).toBeVisible();

  // Members on the agency's date: nobody is assigned to a new unit.
  await expect(page.getByText(new RegExp(`^Nobody is assigned to ${squad} on `))).toBeVisible();

  // A unit with an active unit beneath it is not deactivated: the server says why.
  await tree(page).getByRole('link', { name: force, exact: true }).click();
  await page.getByRole('button', { name: 'Deactivate' }).click();
  await expect(page.getByText('Deactivate or move the units beneath it first.')).toBeVisible();

  // Put back: the squad, then the task force, both inactive and still in the tree.
  await deactivate(page, squad);
  await deactivate(page, force);
  // The task force's own row, not the squad's nested beneath it.
  await expect(forceItem.locator(':scope > div')).toContainText('Inactive');
  noErrors();
});

test('the administrator adds a shift crossing midnight, changes it, and deactivates it again', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Overnight ${Date.now()}`;

  await page.goto('/app/admin/shifts');
  await expect(page.getByRole('heading', { level: 1, name: 'Shifts' })).toBeVisible();
  await page.getByRole('button', { name: 'New shift' }).click();
  let dialog = page.getByRole('dialog', { name: 'New shift' });
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('textbox', { name: /^Starts at/ }).fill('22:00');
  await dialog.getByRole('textbox', { name: /^Ends at/ }).fill('06:00');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`${name} is saved.`)).toBeVisible();
  const card = page.getByRole('list', { name: 'Shifts' }).getByRole('listitem').filter({ has: page.getByRole('heading', { name }) });
  await expect(card).toContainText('Active · 22:00 to 06:00 the next day');

  await card.getByRole('button', { name: `Change ${name}` }).click();
  dialog = page.getByRole('dialog', { name: `Change "${name}"` });
  await dialog.getByRole('textbox', { name: /^Ends at/ }).fill('07:00');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(card).toContainText('22:00 to 07:00 the next day');

  await card.getByRole('button', { name: `Deactivate ${name}` }).click();
  await expect(card).toContainText('Inactive');
  noErrors();
});
