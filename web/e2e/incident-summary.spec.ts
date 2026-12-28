// The incident's header and its folded parts against the real host (roadmap 4.13 PR 1).
import { expect, test } from './test';
import { openFreeIncident, pressModify, signInAsVisitor, watchForErrors } from './helpers';

test('a report started with nothing folds its empty parts, and each opens at its Add form', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  // What the agency requires stays in its place, ready to type in; the rest, the description too, is one card.
  const narratives = page.getByRole('region', { name: 'Narratives' });
  await expect(narratives.getByRole('textbox', { name: /^Title/ })).toBeVisible();
  const folded = page.getByRole('region', { name: 'Not on this report' });
  await expect(folded.getByRole('listitem')).toHaveCount(8);
  await expect(page.getByRole('heading', { level: 2, name: 'Vehicles' })).toHaveCount(0);

  await folded.getByRole('button', { name: 'Add property' }).click();
  await expect(page.getByRole('heading', { name: 'Add property to the report' })).toBeFocused();
  await expect(folded.getByRole('listitem')).toHaveCount(7);

  // A dialog opened from the card has no button to go back to: the part it opened takes the focus.
  await folded.getByRole('button', { name: 'Add a vehicle' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add a vehicle to the report' });
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Vehicles' })).toBeFocused();

  // Read again: the narrative is one line with its button, which takes the report for editing first.
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();
  await expect(narratives).toContainText(/Needed before you/);
  await narratives.getByRole('button', { name: 'Add a narrative' }).click();
  await expect(narratives.getByRole('textbox', { name: /^Title/ })).toBeFocused();
  await expect(page.getByText('You are editing')).toBeVisible();
  noErrors();
});

test('the header follows the save, and stays while the report is edited', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 3);
  const heading = page.getByRole('heading', { level: 1 });
  const cells = page.locator('[data-record-summary]');
  await expect(cells.getByRole('term')).toHaveText(['Who', 'What', 'When', 'Where']);
  await expect(cells.locator('[aria-busy]')).toHaveCount(0);
  const said = await heading.innerText();
  await pressModify(page);
  await expect(page.getByText('You are editing')).toBeVisible();
  await expect(heading).toHaveText(said.replace(/\s+/g, ' '));
  await expect(cells).toBeVisible();
  noErrors();
});
