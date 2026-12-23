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

test('an administrator gives one role a template and hides one from it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const name = `Follow-up ${Date.now()}`;
  await page.goto('/app/narrative-templates');
  await page.getByRole('button', { name: 'New template' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('button', { name: /Everybody in the agency/ }).click();
  // A visitor is a Supervisor, who manages templates and not roles; the roles are named all the same.
  await page.getByRole('option', { name: 'The role Auditor' }).click();
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('textbox', { name: /^Text/ }).fill('Lead:');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`"${name}" is saved.`)).toBeVisible();
  const made = page.getByRole('list', { name: 'Templates for one role' }).getByRole('listitem').filter({ hasText: name });
  await expect(made).toContainText('For Auditor · On');
  await made.getByRole('button', { name: /Switch off/ }).click();
  await expect(made).toContainText('For Auditor · Off');

  // One for everybody, made here so that no other test's list changes, hidden from one role and shown to it again.
  const forAll = `Hidden by role ${Date.now()}`;
  await page.getByRole('button', { name: 'New template' }).click();
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(forAll);
  await dialog.getByRole('textbox', { name: /^Text/ }).fill('Scene:');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const item = page.getByRole('listitem').filter({ hasText: forAll });
  for (const expected of ['Hidden from: Auditor', undefined]) {
    await item.getByRole('button', { name: /Hide by role/ }).click();
    await dialog.getByText('Auditor', { exact: true }).click();
    await dialog.getByRole('button', { name: 'Save' }).click();
    await expect(dialog).toBeHidden();
    if (expected) await expect(item).toContainText(expected);
    else await expect(item).not.toContainText('Hidden from');
  }
  await item.getByRole('button', { name: /Switch off/ }).click();
  await expect(item).toContainText('Off');
  noErrors();
});

test('a writer keeps a template of their own, is offered it, and deletes it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const name = `My check ${Date.now()}`;
  await page.goto('/app/settings');
  const mine = page.getByRole('region', { name: 'Narrative templates' });
  await mine.getByRole('button', { name: 'New template' }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toContainText('No facts of a real report');
  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('textbox', { name: /^Text/ }).fill('Who I spoke to: [role]');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(`"${name}" is saved.`)).toBeVisible();

  // One of the agency's, off this person's list and back.
  await mine.getByText(/^Templates you are given/).click();
  const given = mine.getByRole('list', { name: 'Templates you are given' }).getByRole('listitem').first();
  await given.getByRole('button', { name: /^Hide/ }).click();
  await expect(given).toContainText('Hidden from your list');
  await given.getByRole('button', { name: /^Show/ }).click();
  await expect(given).toContainText('Offered to you');

  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Own template ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  const add = page.getByRole('region', { name: 'Narratives' }).getByRole('form', { name: 'Add a narrative' });
  await add.getByRole('button', { name: /Start from a template/ }).click();
  await page.getByRole('option', { name }).click();
  await add.getByRole('button', { name: 'Insert template' }).click();
  await expect(add.getByRole('textbox', { name: /^Narrative/ })).toHaveValue('Who I spoke to: [role]');
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('');

  await page.goto('/app/settings');
  await mine.getByRole('button', { name: `Delete ${name}` }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect(page.getByText(`"${name}" is deleted.`)).toBeVisible();
  await expect(mine.getByRole('heading', { name })).toHaveCount(0);
  noErrors();
});
