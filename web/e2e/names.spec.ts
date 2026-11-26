import { expect, test } from '@playwright/test';
import { signInAsVisitor, watchForErrors } from './helpers';

test('search by part of a name, refine, and open the profile; Back restores the search', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Names', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Names' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Recently added' })).toBeVisible();

  // An identifier is refused before it reaches the address.
  await page.getByRole('searchbox', { name: /Part of a name/ }).fill('123-45-6789');
  await page.keyboard.press('Enter');
  await expect(page.getByText('That looks like an SSN or a license number', { exact: false })).toBeVisible();
  await expect(page).not.toHaveURL(/q=/);

  await page.getByRole('searchbox', { name: /Part of a name/ }).fill('Carter');
  await page.getByRole('button', { name: 'Refine' }).click();
  await expect(page.getByRole('group', { name: 'Refine by what you know' })).toBeVisible();
  await page.getByRole('textbox', { name: 'Age from' }).fill('18');
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/q=Carter/);
  await expect(page).toHaveURL(/ageMin=18/);
  await expect(page.getByRole('heading', { name: 'Results' })).toBeVisible();

  const row = page.locator('[role="row"][data-href]').filter({ hasText: 'Carter' }).first();
  await row.click();
  await expect(page.getByRole('heading', { level: 1, name: /^Carter, / })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Physical description' })).toBeVisible();
  await expect(page.getByRole('link', { name: /Open in the classic view/ })).toHaveAttribute('href', /^\/names\/\d+$/);

  await page.goBack();
  await expect(page.getByRole('searchbox', { name: /Part of a name/ })).toHaveValue('Carter');

  // The breadcrumb returns to the same search too.
  await page.goForward();
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Names' }).click();
  await expect(page).toHaveURL(/q=Carter/);
  noErrors();
});

test('the results sort in the URL', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/names');
  const header = page.getByRole('columnheader', { name: /Last or business name/ });
  await header.click();
  await expect(page).toHaveURL(/sort=lastname/);
  await expect(header).toHaveAttribute('aria-sort', /ascending|descending/);
  noErrors();
});

test('a name that does not exist says so', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/names/00000000-0000-4000-8000-000000000000');
  await expect(page.getByRole('heading', { level: 1, name: 'Name not found' })).toBeVisible();
  await page.goto('/app/names/not-an-id');
  await expect(page.getByRole('heading', { level: 1, name: 'Name not found' })).toBeVisible();
});

/** Opens a name nobody has locked; `which` picks a different one per test so locks do not meet. */
async function openFreeName(page: import('@playwright/test').Page, which: number) {
  await page.goto('/app/names');
  await page.locator('[role="row"][data-href]').filter({ hasText: 'Not locked' }).nth(which).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
}

test('editing a name under the lock: name case, a client error in the summary, then a save', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openFreeName(page, 3);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const middle = page.getByRole('textbox', { name: 'Middle name' });
  await middle.fill('mcneil');
  await middle.blur();
  await expect(middle).toHaveValue('McNeil');

  const weight = page.getByRole('textbox', { name: 'Weight (lb)' });
  await weight.fill('5000');
  await page.getByRole('button', { name: /^Save/ }).click();
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await weight.fill('180');

  const phone = page.getByRole('textbox', { name: 'Primary phone' });
  await phone.fill('972-555-0142');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByText('972-555-0142')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  noErrors();
});

test('a name another user is editing is read only and says so', async ({ browser }) => {
  const a = await (await browser.newContext()).newPage();
  const b = await (await browser.newContext()).newPage();
  await signInAsVisitor(a);
  await openFreeName(a, 4);
  const url = a.url();
  await a.getByRole('button', { name: /^Modify/ }).click();
  await expect(a.getByText('You are editing')).toBeVisible();

  await signInAsVisitor(b);
  await b.goto(url);
  await expect(b.getByText(/Read only while/)).toBeVisible();
  // Modify asks the server, which refuses and names the holder (take-over: lock-takeover.spec.ts).
  await b.getByRole('button', { name: /^Modify/ }).click();
  await expect(b.getByRole('alert').filter({ hasText: /is editing this name/ })).toBeVisible();
  await expect(b.getByText('You are editing')).toHaveCount(0);

  await a.getByRole('button', { name: /^Release/ }).click();
  await expect(a.getByRole('button', { name: /^Modify/ })).toBeVisible();
});

test('a save that makes the name match another shows the possible duplicates and saves nothing', async ({ page }) => {
  await signInAsVisitor(page);
  await openFreeName(page, 5);
  await page.getByRole('button', { name: /^Modify/ }).click();
  // Make this person look like the seeded Marcus James Carter, born 03/12/1994.
  await page.getByRole('textbox', { name: 'Last name' }).fill('Carter');
  await page.getByRole('textbox', { name: 'First name' }).fill('Marcus');
  await page.getByRole('textbox', { name: 'Middle name' }).fill('James');
  await page.getByLabel('Date of birth').fill('1994-03-12');
  await page.getByRole('button', { name: /^Save/ }).click();
  const review = page.getByRole('heading', { name: /Possible duplicate|already in the index/ });
  await expect(review).toBeFocused();
  await expect(page.getByRole('link', { name: /Carter, Marcus/ }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save anyway' })).toBeVisible();
  // Leave the seeded names as they were: discard rather than save the look-alike.
  await page.getByRole('button', { name: /^Release/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
});
