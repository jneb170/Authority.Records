// The Charges screen (classic retirement B5b): the classic address lands on it, a visitor (a Supervisor, who holds
// charge.seed but not admin.charges) browses the seeded Texas catalog with nothing to change, and the demo administrator
// adds an agency charge, changes it, switches it off and deletes it, leaving the catalog as it found it.
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

test('a Supervisor browses the catalog at the classic address, with nothing to change', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);

  await page.goto('/admin/charges?returnUrl=https://example.org');
  await expect(page).toHaveURL(/\/app\/admin\/charges$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Charges' })).toBeVisible();
  await expect(page.getByText(/Only administrators can change it/)).toBeVisible();
  await page.getByRole('searchbox', { name: /^Find a charge/ }).fill('burglary habitation');
  const table = page.getByRole('grid', { name: 'Charges' });
  await expect(table.getByRole('rowheader', { name: /Burglary/i }).first()).toBeVisible();
  await expect(page.getByRole('columnheader', { name: 'DPS code' })).toBeVisible();
  await expect(page.getByRole('button', { name: /Add charge/ })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^Switch off/ })).toHaveCount(0);
  noErrors();
});

test('an administrator adds a charge, changes it, switches it off and deletes it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.goto('/app/admin/charges');

  const name = `E2E ordinance ${Date.now()}`;
  await page.getByRole('button', { name: /^Add charge/ }).click();
  const add = page.getByRole('dialog', { name: 'Add a charge' });
  await add.getByRole('textbox', { name: /^Offense name/ }).fill(name);
  await add.getByRole('button', { name: /Level \/ degree/ }).click();
  await page.getByRole('option', { name: 'Class C misdemeanor' }).click();
  await add.getByRole('textbox', { name: /^Statute/ }).fill('CO');
  await add.getByRole('textbox', { name: /^Citation/ }).fill('12-4');
  // A React Aria checkbox: Space on the box, as from the keyboard.
  const eligible = add.getByRole('checkbox', { name: /Citation eligible/ });
  await eligible.focus();
  await page.keyboard.press('Space');
  await expect(eligible).toBeChecked();
  await add.getByRole('button', { name: 'Add' }).click();
  await expect(page.getByText(`“${name}” is added to the catalog.`)).toBeVisible();

  await page.getByRole('searchbox', { name: /^Find a charge/ }).fill(name);
  const row = page.getByRole('row', { name: new RegExp(name) });
  await expect(row).toContainText('CO 12-4');
  await expect(row).toContainText('Agency');

  await row.getByRole('button', { name: `Change ${name}` }).click();
  const change = page.getByRole('dialog', { name: `Change “${name}”` });
  await change.getByRole('textbox', { name: /^Offense name/ }).fill(`${name} amended`);
  await change.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`“${name} amended” is saved.`)).toBeVisible();

  await page.getByRole('button', { name: `Switch off ${name} amended` }).click();
  await expect(page.getByText(`“${name} amended” is switched off`)).toBeVisible();

  await page.getByRole('button', { name: `Delete ${name} amended` }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect(page.getByText(`“${name} amended” is deleted.`)).toBeVisible();
  await expect(page.getByText('No charges found.')).toBeVisible();
  noErrors();
});
