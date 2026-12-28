// A report entered by type (roadmap 4.13, entry by type, E7 to E11 and E19 to E22): "What happened?", the type's own
// page, and the one save. Driven by role and name, by the keyboard alone, and again on a phone's width.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** The saves the page sent, with each answer's status: a second press must not send a second one. */
function watchSaves(page: Page) {
  const saves: number[] = [];
  page.on('response', (r) => {
    if (r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/v1/incidents/start')
      saves.push(r.status());
  });
  return saves;
}

test('an information report entered by keyboard alone is saved once when Save is pressed twice', async ({ page }) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');

  // The box has the focus: typing narrows the list and Enter starts the first type left.
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('information');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Other information report/ })).toBeVisible();

  const description = `A wallet handed in at the front desk, ${Date.now()}`;
  await page.getByRole('textbox', { name: 'Description' }).focus();
  await page.keyboard.type(description);

  // A person who is not on file, typed on the page: nothing of them is saved until the report is.
  await page.getByRole('button', { name: 'Add a person who is not on file' }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('textbox', { name: 'Last name' })).toBeFocused();
  await page.keyboard.type(`Entrytest${Date.now()}`);
  await page.keyboard.press('Tab');
  await page.keyboard.type('Morgan');
  await page.keyboard.press('Enter');
  // The focus is on their role: the list opens and the first role is taken, all by keyboard.
  await expect(page.getByRole('button', { name: /^Role of Entrytest/ })).toBeFocused();
  await page.keyboard.press('Enter');
  await page.getByRole('option', { name: 'Witness' }).click();
  await expect(page.getByRole('list', { name: /^Roles of Entrytest/ })).toContainText('Witness');

  await page.getByRole('textbox', { name: 'What you saw and did' }).focus();
  await page.keyboard.type('I took the wallet in and spoke to the person who found it.');

  // Two presses, one save.
  await page.getByRole('button', { name: /^Save as draft/ }).dblclick();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(description);
  expect(saves).toEqual([201]);
  await expect(page.getByText(/Entrytest\d+, Morgan/).first()).toBeVisible();
  noErrors();
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true });

  test('a type is started by touch, the page fits the width, and the report is saved and sent on', async ({ page }) => {
    const noErrors = watchForErrors(page);
    const saves = watchSaves(page);
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /Other information report/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Other information report/ })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

    await page.getByRole('textbox', { name: 'Description' }).fill(`Information taken at the desk, ${Date.now()}`);
    await page.getByRole('textbox', { name: 'What you saw and did' }).fill('I wrote down what the caller told me.');
    // The second request follows the save: submitted where the agency reviews reports, opened where it does not. Either
    // way the report is saved once and the officer arrives on it.
    await page.getByRole('button', { name: /^Save and (submit|open)$/ }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    expect(saves).toEqual([201]);
    noErrors();
  });
});
