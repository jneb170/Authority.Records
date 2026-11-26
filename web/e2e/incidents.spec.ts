import { expect, test } from '@playwright/test';
import { openFreeIncident, signInAsVisitor, watchForErrors } from './helpers';

test('the list sorts and pages in the URL, so Back restores it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const header = page.getByRole('columnheader', { name: /Incident #/ });
  await header.click();
  await expect(page).toHaveURL(/sort=incident/);
  await expect(header).toHaveAttribute('aria-sort', /ascending|descending/);
  await page.reload();
  await expect(page.getByRole('columnheader', { name: /Incident #/ })).toHaveAttribute(
    'aria-sort',
    /ascending|descending/,
  );
  await page.goBack();
  await expect(page).not.toHaveURL(/sort=incident/);
  await expect(page.getByRole('columnheader', { name: /Created/ })).toHaveAttribute('aria-sort', 'descending');
  noErrors();
});

test('editing under the lock: keyboard shortcuts, a client error in the summary, then a save', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeIncident(page, 0);

  await page.keyboard.press('F2');
  await expect(page.getByText('You are editing')).toBeVisible();

  const number = page.getByRole('textbox', { name: /Incident number/ });
  const original = await number.inputValue();
  await number.fill('');
  await page.keyboard.press('Alt+s');
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await summary.getByRole('link', { name: /Incident number/ }).click();
  await expect(number).toBeFocused();

  await number.fill(original);
  const edited = `Edited in the new interface ${Date.now()}`;
  await page.getByRole('textbox', { name: 'Description' }).fill(edited);
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  // The edit reached the server and the untouched number went back as it was: read the record again.
  await page.reload();
  await expect(page.getByRole('textbox', { name: 'Description' })).toHaveValue(edited);
  await expect(page.getByRole('textbox', { name: /Incident number/ })).toHaveValue(original);
  noErrors();
});

test('a record another user is editing is read only and says who when Modify is refused', async ({ browser }) => {
  const a = await (await browser.newContext()).newPage();
  const b = await (await browser.newContext()).newPage();
  await signInAsVisitor(a);
  await openFreeIncident(a, 1);
  const url = a.url();
  await a.getByRole('button', { name: /^Modify/ }).click();
  await expect(a.getByText('You are editing')).toBeVisible();

  await signInAsVisitor(b);
  await b.goto(url);
  await expect(b.getByText(/Read only while/)).toBeVisible();
  await expect(b.getByRole('textbox', { name: 'Description' })).toHaveAttribute('readonly', '');
  // Modify asks the server, which refuses and names the holder (take-over: lock-takeover.spec.ts).
  await b.getByRole('button', { name: /^Modify/ }).click();
  await expect(b.getByRole('alert').filter({ hasText: /is editing this incident/ })).toBeVisible();
  await expect(b.getByRole('textbox', { name: 'Description' })).toHaveAttribute('readonly', '');

  await a.getByRole('button', { name: /^Release/ }).click();
  await expect(a.getByRole('button', { name: /^Modify/ })).toBeVisible();
});

test('releasing with unsaved changes asks first, and Cancel keeps them', async ({ page }) => {
  await signInAsVisitor(page);
  await openFreeIncident(page, 2);
  await page.getByRole('button', { name: /^Modify/ }).click();
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Discard your changes?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(description).toHaveValue('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
});
