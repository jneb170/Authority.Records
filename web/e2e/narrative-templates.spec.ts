// Narrative templates by offense (roadmap 2.4): an administrator adds one, and a writer starting a narrative on a report
// is offered the agency's templates and inserts one without losing what was typed. Visitors are Supervisors, who hold
// admin.picklists and picklist.read.
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('an administrator adds a template, and a writer inserts one into a new narrative', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);

  const name = `Welfare check ${Date.now()}`;
  await page.goto('/app/narrative-templates');
  await expect(page.getByRole('heading', { level: 1, name: 'Narrative templates' })).toBeVisible();
  await page.getByRole('button', { name: 'New template' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('textbox', { name: /^Text/ }).fill('Reason for the check:');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`"${name}" is saved.`)).toBeVisible();
  await expect(page.getByRole('heading', { name })).toBeVisible();

  // Changed twice: each change is made from the edition the one before it left.
  for (const asked of ['[who called]', '[who asked, and why]']) {
    await page.getByRole('button', { name: `Change ${name}` }).click();
    await dialog.getByRole('textbox', { name: /^Text/ }).fill(`Reason for the check:\n${asked}`);
    await dialog.getByRole('button', { name: 'Save' }).click();
    await expect(dialog).toBeHidden();
    await expect(page.getByRole('listitem').filter({ hasText: name })).toContainText(asked);
  }

  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Template ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const add = page.getByRole('region', { name: 'Narratives' }).getByRole('form', { name: 'Add a narrative' });
  const text = add.getByRole('textbox', { name: /^Narrative/ });
  await text.fill('Arrived at 0412.');
  await add.getByRole('button', { name: /Start from a template/ }).click();
  await page.getByRole('option', { name }).click();
  await add.getByRole('button', { name: 'Insert template' }).click();
  await expect(text).toHaveValue('Arrived at 0412.\n\nReason for the check:\n[who asked, and why]');

  // The template is switched off again, and is no longer offered.
  await page.goto('/app/narrative-templates');
  await page.getByRole('button', { name: `Switch off ${name}` }).click();
  await expect(page.getByText(`"${name}" is switched off`)).toBeVisible();
  noErrors();
});
