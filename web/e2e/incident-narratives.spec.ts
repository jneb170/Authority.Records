// Narratives on the incident editor (Documents/specs/web-incidents.md, PR 4): added at once, edited under the
// narrative's own lock, deleted after a confirmation.
import { expect, test } from '@playwright/test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('a narrative is added, edited under its own lock, and deleted', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Narratives ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const section = page.getByRole('region', { name: 'Narratives' });
  await expect(section.getByText('No narratives on this report yet.')).toBeVisible();

  // The readiness list's narrative item takes the focus to the new narrative's title.
  await page
    .getByRole('region', { name: /Before you/ })
    .getByRole('link', { name: 'a narrative' })
    .click();
  const title = section.getByRole('textbox', { name: /^Title/ });
  await expect(title).toBeFocused();

  const add = section.getByRole('form', { name: 'Add a narrative' });
  await add.getByRole('button', { name: /Add narrative/ }).click();
  await expect(add.getByText('Enter a title.')).toBeVisible();
  await title.fill('Initial report');
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('Officer arrived at 14:30.\nSpoke with the caller.');
  await add.getByRole('button', { name: /Add narrative/ }).click();
  await expect(section.getByText('Narrative “Initial report” added.')).toBeVisible();
  const item = section.getByRole('article', { name: 'Initial report' });
  await expect(item).toContainText('Spoke with the caller.');
  await expect(page.getByRole('region', { name: /Before you/ }).getByRole('link', { name: 'a narrative' })).toHaveCount(
    0,
  );

  await item.getByRole('button', { name: /Edit/ }).click();
  const editor = section.getByRole('form', { name: /Edit the narrative/ });
  const text = editor.getByRole('textbox', { name: /^Narrative/ });
  await expect(text).not.toHaveAttribute('readonly', '');
  await text.fill('Officer arrived at 14:30.\nSpoke with the caller and a witness.');
  await editor.getByRole('button', { name: 'Save and keep editing' }).click();
  await expect(editor.getByText('Saved. You are still editing.')).toBeVisible();
  await editor.getByRole('button', { name: /^Save$/ }).click();
  await expect(section.getByRole('article', { name: 'Initial report' })).toContainText('and a witness');

  await section
    .getByRole('article', { name: 'Initial report' })
    .getByRole('button', { name: /Delete/ })
    .click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete narrative' }).click();
  await expect(section.getByText('No narratives on this report yet.')).toBeVisible();
  noErrors();
});

test('a narrative being added stays on screen when the report leaves edit mode, and can still be added', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Narrative kept ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const section = page.getByRole('region', { name: 'Narratives' });
  const add = section.getByRole('form', { name: 'Add a narrative' });
  await add.getByRole('textbox', { name: /^Title/ }).fill('Typed before release');
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('This text must not be lost.');

  // Releasing the report's lock ends edit mode; the narrative's text stays, with a way to add or discard it.
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByText('You are editing')).toHaveCount(0);
  await expect(add.getByText('The report left edit mode; your narrative is still here.')).toBeVisible();
  await expect(add.getByRole('textbox', { name: /^Narrative/ })).toHaveValue('This text must not be lost.');

  await add.getByRole('button', { name: /Add narrative/ }).click();
  await expect(section.getByRole('article', { name: 'Typed before release' })).toContainText(
    'This text must not be lost.',
  );
  await expect(section.getByRole('form', { name: 'Add a narrative' })).toHaveCount(0);
  noErrors();
});

test('leaving with unsaved narrative text asks first, and staying keeps the text', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Narrative leave ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const add = page.getByRole('region', { name: 'Narratives' }).getByRole('form', { name: 'Add a narrative' });
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('Not saved yet.');
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Incidents' }).click();
  const ask = page.getByRole('alertdialog', { name: /Leave without saving/ });
  await expect(ask).toBeVisible();
  await ask.getByRole('button', { name: 'Cancel' }).click();
  await expect(add.getByRole('textbox', { name: /^Narrative/ })).toHaveValue('Not saved yet.');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  noErrors();
});
