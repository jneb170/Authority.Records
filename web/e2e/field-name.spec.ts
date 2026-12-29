// The third field test (roadmap 1.23 D21, PR 8), on the phone and the upright tablet: a name found, opened, changed and
// saved with taps alone. The Sections menu takes the officer down a page several screens long, and Save is in the bar.
import { expect, test } from './test';
import { goToSection, signInAsVisitor, watchForErrors } from './helpers';

test('a name is found, corrected and saved with taps alone', async ({ page }, info) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/names');
  // A seeded person for each profile, so that the two runs do not meet on one lock.
  const [last, first] = info.project.name === 'phone' ? ['Crane', 'Tobias'] : ['Corbin', 'Lena'];
  const box = page.getByRole('searchbox', { name: /Part of a name/ });
  await box.tap();
  await box.fill(`${last}, ${first}`);
  await page.getByRole('button', { name: 'Search', exact: true }).tap();
  await expect(page.getByRole('heading', { name: 'Recently added' })).toBeHidden();
  await page.locator('[role="row"][data-href]').filter({ hasText: first }).first().tap();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(last);

  await page.getByRole('button', { name: /^Modify/ }).tap();
  const editing = page.getByRole('group', { name: 'Editing' });
  await expect(editing).toBeVisible();

  await goToSection(page, 'Physical description');
  const weight = page.getByRole('textbox', { name: 'Weight (lb)' });
  // A weight it does not have yet, so that a second run changes something too.
  const next = (await weight.inputValue()) === '183' ? '184' : '183';
  await weight.tap();
  await weight.fill(next);
  const save = editing.getByRole('button', { name: /^Save/ });
  await expect(save).toBeInViewport({ ratio: 1 });
  await save.tap();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByRole('group', { name: 'Viewing' })).toBeVisible();

  // Read back from the server, by the same menu.
  await page.reload();
  await goToSection(page, 'Physical description');
  await expect(page.getByRole('region', { name: 'Physical description' })).toContainText(`${next} lb`);
  noErrors();
});
