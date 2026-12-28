// Entry types (roadmap 4.13, entry by type, PR 8b): the "What happened?" list an administrator keeps. Visitors are
// Supervisors, who hold admin.picklists and charge.read. The agency's twelve defaults are there on the first read; the type
// this test adds is switched off at its end, since a type is never deleted.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('an administrator adds a type on a pattern, chooses a charge, reorders and switches it off', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);

  await page.goto('/app/entry-types');
  await expect(page.getByRole('heading', { level: 1, name: 'Entry types' })).toBeVisible();
  const crime = page.getByRole('list', { name: 'What happened?' });
  await expect(crime.getByRole('heading', { level: 3, name: 'Theft', exact: true })).toBeVisible();
  await expect(
    page.getByRole('list', { name: 'No crime, but worth a report' }).getByRole('heading', { level: 3 }),
  ).toHaveCount(4);

  // Add a type on the Theft pattern, with its kind chosen ahead, a part open and one charge.
  const name = `Porch theft ${Date.now()}`;
  await page.getByRole('button', { name: 'Add a type' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('textbox', { name: /^Hint/ }).fill('A package taken after delivery');
  await dialog.getByRole('button', { name: /Asks like/ }).click();
  await page.getByRole('option', { name: 'Theft', exact: true }).click();
  await expect(dialog.getByText(/Only for what that covers: a robbery or a sex offense/)).toBeVisible();
  await dialog.getByRole('button', { name: /Kind/ }).click();
  await page.getByRole('option', { name: /^Anything else/ }).click();
  // A React Aria checkbox: Space on the box, as from the keyboard.
  const witness = dialog.getByRole('checkbox', { name: 'Witness' });
  await witness.focus();
  await page.keyboard.press('Space');
  await expect(witness).toBeChecked();

  const charges = dialog.getByRole('group', { name: 'Charges' });
  await expect(charges).toContainText('Now: Puts no charge on the report.');
  // Typed and chosen from the keyboard: fill() may scroll the dialog after the list has opened, which closes it, and the
  // list's "Searching…" line is an option too, so a result is waited for by its words.
  await charges.getByRole('combobox', { name: /Add a charge/ }).focus();
  await page.keyboard.type('burglary of vehicles');
  await expect(page.getByRole('option', { name: /burglary of vehicles/i }).first()).toBeVisible();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await expect(charges.getByRole('list', { name: 'This type’s charges' }).getByRole('listitem')).toHaveCount(1);
  await expect(charges).toContainText('Now: Puts its charge on the report.');

  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`“${name}” is added, switched on.`)).toBeVisible();
  const added = crime.getByRole('listitem').filter({ has: page.getByRole('heading', { level: 3, name }) });
  await expect(added).toContainText('A package taken after delivery');
  await expect(added).toContainText('Kind: Anything else, a yard or a porch among them (23H)');
  await expect(added).toContainText('Starts open: Witness');
  await expect(added).toContainText('Puts its charge on the report.');

  // Changed from the edition the add left: the hint, and the type keeps its charge.
  await page.getByRole('button', { name: `Change ${name}` }).click();
  await expect(dialog.getByText('Asks like Theft.')).toBeVisible();
  await dialog.getByRole('textbox', { name: /^Hint/ }).fill('Taken from a porch after delivery');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`“${name}” is saved.`)).toBeVisible();
  await expect(added).toContainText('Taken from a porch after delivery');

  // Reorder: the new type was added last, and moves up one place among the types of its group.
  const names = crime.getByRole('heading', { level: 3 });
  const before = await names.allTextContents();
  expect(before[before.length - 1]).toBe(name);
  await page.getByRole('button', { name: 'Change the order' }).click();
  await dialog.getByRole('button', { name: `Move ${name} up` }).click();
  await dialog.getByRole('button', { name: 'Save the order' }).click();
  await expect(page.getByText('The order is saved.')).toBeVisible();
  await expect(names.nth(before.length - 2)).toHaveText(name);

  // Switch it off: it stays on the list, marked, and can be switched on again.
  await page.getByRole('button', { name: `Switch off ${name}` }).click();
  await expect(page.getByText(`“${name}” is switched off: no new report starts from it.`)).toBeVisible();
  await expect(added).toContainText('Off');
  await expect(page.getByRole('button', { name: `Switch on ${name}` })).toBeVisible();
  noErrors();
});
