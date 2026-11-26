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
