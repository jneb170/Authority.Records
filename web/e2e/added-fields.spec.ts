// The Added fields page (roadmap 4.11 PR 1): the demo administrator adds a field to incident reports, tries an
// answer on the made-up incident, switches it on, locks it, moves it, switches it off and deletes it, leaving the agency's fields
// as they were. Visitors are Supervisors, who hold no admin.config.
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

test('a Supervisor is not offered the page and is told their role cannot use it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/admin/added-fields');
  await expect(page.getByRole('heading', { level: 1, name: 'Added fields' })).toBeVisible();
  await expect(page.getByText('Your role cannot manage added fields.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Add a field' })).toHaveCount(0);
  await expect(page.getByRole('link', { name: 'Added fields' })).toHaveCount(0);
  noErrors();
});

test('an administrator adds a field, tries it, switches it on, changes, moves and deletes it', async ({ page }) => {
  // 422 is the question about a name the report already has, which this test asks for on purpose.
  const noErrors = watchForErrors(page, [422]);
  await signInAsAdmin(page);
  await page.goto('/app/admin/added-fields');

  const name = `Reporter's IP address ${Date.now()}`;
  const list = page.getByRole('list', { name: 'Added fields' });
  const item = list.getByRole('listitem').filter({ hasText: name });
  const dialog = page.getByRole('dialog');

  await page.getByRole('button', { name: 'Add a field' }).click();
  // A name the report already has is asked about first.
  await dialog.getByRole('textbox', { name: /^Name/ }).fill('Weapon');
  await dialog.getByRole('button', { name: /What kind of answer/ }).click();
  await page.getByRole('option', { name: /^IP address/ }).click();
  await dialog.getByRole('button', { name: 'Save, switched off' }).click();
  const question = page.getByRole('alertdialog', { name: 'The report already has this field' });
  await expect(question).toBeVisible();
  await question.getByRole('button', { name: 'Go back' }).click();

  await dialog.getByRole('textbox', { name: /^Name/ }).fill(name);
  await dialog.getByRole('textbox', { name: /^Line of help/ }).fill('From the online report.');
  await dialog.getByRole('button', { name: /Who is it about/ }).click();
  await page.getByRole('option', { name: 'Reporting party', exact: true }).click();
  const sample = dialog.getByRole('group', { name: 'Sample incident' });
  await sample.getByRole('textbox', { name: new RegExp(name) }).fill('203.0.113.5');
  await sample.getByRole('button', { name: 'Check the answer' }).click();
  await expect(sample.getByText('A report would keep it as 203.0.113.5')).toBeVisible();
  await dialog.getByRole('button', { name: 'Save, switched off' }).click();
  await expect(page.getByText(`“${name}” is saved, switched off.`, { exact: false })).toBeVisible();
  await expect(item).toContainText('Off');

  await item.getByRole('button', { name: /^Preview and switch on/ }).click();
  await dialog.getByRole('button', { name: 'Switch on' }).click();
  await expect(page.getByText(`“${name}” is switched on.`)).toBeVisible();
  await expect(item).toContainText('On');

  await item.getByRole('button', { name: /^Change/ }).click();
  await dialog
    .getByRole('radiogroup', { name: 'Who can change it?' })
    .getByText('Only people allowed to change locked fields')
    .click();
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(item).toContainText(/locked/i);

  // The newest field is last; it moves up one place, and the page shows the new order.
  const names = () => list.getByRole('heading', { level: 3 }).allTextContents();
  const before = await names();
  await page.getByRole('button', { name: 'Change the order' }).click();
  await dialog.getByRole('button', { name: `Move ${name} up` }).click();
  await dialog.getByRole('button', { name: /^Save/ }).click();
  await expect(dialog).toBeHidden();
  await expect.poll(async () => (await names()).indexOf(name)).toBe(before.indexOf(name) - 1);

  await item.getByRole('button', { name: /^Switch off/ }).click();
  await expect(page.getByText(`“${name}” is switched off.`)).toBeVisible();
  await item.getByRole('button', { name: /^Delete/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect(page.getByText(`“${name}” is deleted.`)).toBeVisible();
  await expect(item).toHaveCount(0);
  noErrors();
});
