// Narratives on the incident editor (Documents/specs/web-incidents.md, PR 4): added at once, edited under the
// narrative's own lock, deleted after a confirmation.
import { expect, test } from './test';
import { pressModify, signInAsVisitor, watchForErrors } from './helpers';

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

// Post-MVP item 12: what kind a narrative is and who wrote it (Documents/specs/narrative-kinds.md).
test('a new narrative starts as a report, names its writer, and can be given another kind or none', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Narrative kinds ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const section = page.getByRole('region', { name: 'Narratives' });
  const add = section.getByRole('form', { name: 'Add a narrative' });
  // The form of a report's own narrative starts as "Report"; the writer chooses another.
  const kind = add.getByRole('button', { name: /Kind/ });
  await expect(kind).toContainText('Report');
  await kind.click();
  await page.getByRole('option', { name: 'Statement' }).click();
  await add.getByRole('textbox', { name: /^Title/ }).fill('Caller');
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('The caller heard glass break.');
  await add.getByRole('button', { name: /Add narrative/ }).click();
  await expect(section.getByText('Narrative “Caller” added.')).toBeVisible();
  // The next one starts as a report again.
  await expect(kind).toContainText('Report');

  const item = section.getByRole('article', { name: 'Caller' });
  await expect(item.getByRole('heading')).toContainText('Statement');
  // The writer is named, never as "Unknown" for a signed-in person with a name.
  await expect(item).toContainText(/Written by \S+/);
  await expect(item).not.toContainText('Written by Unknown');

  await item.getByRole('button', { name: /Edit/ }).click();
  const editor = section.getByRole('form', { name: /Edit the narrative/ });
  await expect(editor.getByRole('textbox', { name: /^Narrative/ })).not.toHaveAttribute('readonly', '');
  const editorKind = editor.getByRole('button', { name: /Kind/ });
  await expect(editorKind).toContainText('Statement');
  await editorKind.click();
  await page.getByRole('option', { name: 'No kind' }).click();
  await editor.getByRole('button', { name: /^Save$/ }).click();
  await expect(section.getByRole('article', { name: 'Caller' }).getByRole('heading')).toHaveText('Caller');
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

test('a narrative another user is editing can be taken over with a reason, then edited from the newest version', async ({
  browser,
}) => {
  // The holder edits a narrative, then releases the report but keeps the narrative's own lock.
  const holder = await (await browser.newContext()).newPage();
  await signInAsVisitor(holder);
  await holder.goto('/app/incidents/new');
  await holder.getByRole('textbox', { name: 'Description' }).fill(`Narrative take-over ${Date.now()}`);
  await holder.getByRole('button', { name: /Create report/ }).click();
  await expect(holder.getByText('You are editing')).toBeVisible();
  const url = holder.url();
  const add = holder.getByRole('region', { name: 'Narratives' }).getByRole('form', { name: 'Add a narrative' });
  await add.getByRole('textbox', { name: /^Title/ }).fill('Held narrative');
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('Written by the holder.');
  await add.getByRole('button', { name: /Add narrative/ }).click();
  await holder.getByRole('article', { name: 'Held narrative' }).getByRole('button', { name: /Edit/ }).click();
  const held = holder.getByRole('form', { name: /Edit the narrative/ });
  await expect(held.getByRole('textbox', { name: /^Narrative/ })).not.toHaveAttribute('readonly', '');
  await holder.getByRole('button', { name: /^Release/ }).click();
  await expect(holder.getByText('You are editing')).toHaveCount(0);

  // Another visitor (a Supervisor, whom the default LockTakeoverRoles allows) is refused, then takes over.
  const taker = await (await browser.newContext()).newPage();
  const takerErrors = watchForErrors(taker, [409]);
  await signInAsVisitor(taker);
  await taker.goto(url);
  await pressModify(taker);
  await expect(taker.getByText('You are editing')).toBeVisible();
  await taker.getByRole('article', { name: 'Held narrative' }).getByRole('button', { name: /Edit/ }).click();
  // The holder saves once more after the taker's page loaded: the take-over must start from that newest version.
  await held.getByRole('textbox', { name: /^Narrative/ }).fill('Written by the holder, then updated.');
  await held.getByRole('button', { name: 'Save and keep editing' }).click();
  await expect(held.getByText('Saved. You are still editing.')).toBeVisible();

  await taker.getByRole('button', { name: 'Take over the lock' }).click();
  const dialog = taker.getByRole('dialog', { name: /Take over/ });
  await dialog.getByRole('textbox', { name: /^Reason/ }).fill('Holder off shift');
  await dialog.getByRole('button', { name: 'Take over and edit' }).click();

  const editor = taker.getByRole('form', { name: /Edit the narrative/ });
  const text = editor.getByRole('textbox', { name: /^Narrative/ });
  await expect(text).not.toHaveAttribute('readonly', '');
  await expect(text).toHaveValue('Written by the holder, then updated.');
  await expect(editor.getByRole('textbox', { name: /^Title/ })).toBeFocused();
  takerErrors();
});
