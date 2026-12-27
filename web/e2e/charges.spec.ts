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

// Finding a charge faster (post-MVP item 11): the supplied shorthand finds its charge in a picker, with the readable
// name over the state's own; the administrator adds a shorthand of the agency's and moves a charge up, the picker
// follows both, and the list is left as it was found.
test('shorthand finds a charge, and an administrator adds the agency’s own and moves a charge up', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  await page.goto('/app/admin/charges');
  await page.getByRole('button', { name: /^Shorthand and order/ }).click();
  const panel = page.getByRole('region', { name: 'How officers find a charge' });
  await expect(panel.getByRole('heading', { name: 'Shorthand' })).toBeVisible();

  // The supplied list, in the panel's own picker.
  const picker = panel.getByRole('combobox', { name: 'Move a charge up' });
  await picker.fill('bmv');
  const first = page.getByRole('option').first();
  await expect(first).toContainText('Burglary of a vehicle');
  await expect(first).toContainText('BURGLARY OF VEHICLES');
  await picker.fill('theft 450');
  await expect(page.getByRole('option').first()).toContainText('For a value of $450, by value alone');

  // The agency's own shorthand.
  const words = `e2e${Date.now()}`;
  await picker.fill('');
  await panel.getByRole('button', { name: /^Add shorthand/ }).click();
  const add = page.getByRole('dialog', { name: 'Add a shorthand' });
  await add.getByRole('textbox', { name: /^Officers type/ }).fill(words);
  await add.getByRole('textbox', { name: /^It finds/ }).fill('PC 49.04');
  await add.getByRole('button', { name: 'Add' }).click();
  await expect(panel.getByText(`“${words}” is added.`)).toBeVisible();
  // Changed twice, each saved over the one before.
  await panel.getByRole('button', { name: `Switch off ${words}` }).click();
  await expect(panel.getByText(`“${words}” is switched off: the pickers find nothing by it.`)).toBeVisible();
  await panel.getByRole('button', { name: `Switch on ${words}` }).click();
  await expect(panel.getByText(`“${words}” is switched on.`)).toBeVisible();
  await picker.fill(words);
  await expect(page.getByRole('option').first()).toContainText('Driving while intoxicated');

  // Moved up: the charge joins the list, and leaves it again.
  await page.getByRole('option').first().click();
  const movedUp = panel.getByRole('list', { name: 'Charges moved up' });
  await expect(movedUp.getByRole('listitem')).toContainText(['DRIVING WHILE INTOXICATED']);
  await movedUp
    .getByRole('button', { name: /^Take off/ })
    .first()
    .click();
  await expect(movedUp).toHaveCount(0);

  await panel.getByRole('button', { name: `Remove ${words}` }).click();
  await expect(panel.getByText(`“${words}” is removed.`)).toBeVisible();
  noErrors();
});
