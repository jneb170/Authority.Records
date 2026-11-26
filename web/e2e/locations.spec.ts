import { expect, test, type Page } from '@playwright/test';
import { signInAsVisitor, watchForErrors } from './helpers';

async function openLocations(page: Page) {
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Locations' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Locations' })).toBeVisible();
}

/** Opens a location nobody has locked; `which` keeps tests that leave a lock behind apart. */
async function openFreeLocation(page: Page, which: number) {
  await page.locator('[role="row"][data-href]').filter({ hasText: 'Not locked' }).nth(which).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
}

test('the list filters, sorts and pages in the URL, so Back restores it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openLocations(page);

  await page.getByRole('searchbox', { name: /Address or place/ }).fill('15th');
  await page.getByRole('button', { name: 'Search' }).click();
  await expect(page).toHaveURL(/q=15th/);
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toContainText('15th');

  const city = page.getByRole('columnheader', { name: /City/ });
  await city.click();
  await expect(page).toHaveURL(/sort=city/);
  await expect(city).toHaveAttribute('aria-sort', /ascending|descending/);

  await page.goBack();
  await expect(page).not.toHaveURL(/sort=city/);
  await expect(page.getByRole('searchbox', { name: /Address or place/ })).toHaveValue('15th');
  await page.getByRole('button', { name: 'Clear' }).click();
  await expect(page).not.toHaveURL(/q=/);
  noErrors();
});

test('editing under the lock: a client error in the summary, then a save that is read back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openLocations(page);
  await openFreeLocation(page, 0);

  await page.keyboard.press('F2');
  await expect(page.getByText('You are editing')).toBeVisible();
  const street = page.getByRole('textbox', { name: /Street name/ });
  const original = await street.inputValue();
  await street.fill('   ');
  await page.keyboard.press('Alt+s');
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await summary.getByRole('link', { name: /Street name/ }).click();
  await expect(street).toBeFocused();

  await street.fill(original);
  const comment = `Gate code with dispatch ${Date.now()}`;
  await page.getByRole('textbox', { name: 'Comments' }).fill(comment);
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await page.reload();
  await expect(page.getByRole('textbox', { name: 'Comments' })).toHaveValue(comment);
  noErrors();
});

test('a location another user is editing is read only and says so', async ({ browser }) => {
  const a = await (await browser.newContext()).newPage();
  const b = await (await browser.newContext()).newPage();
  await signInAsVisitor(a);
  await openLocations(a);
  await openFreeLocation(a, 1);
  const url = a.url();
  await a.getByRole('button', { name: /^Modify/ }).click();
  await expect(a.getByText('You are editing')).toBeVisible();

  await signInAsVisitor(b);
  await b.goto(url);
  await expect(b.getByText(/Read only while/)).toBeVisible();
  await expect(b.getByRole('button', { name: /^Modify/ })).toHaveCount(0);
  await expect(b.getByRole('textbox', { name: 'Comments' })).toHaveAttribute('readonly', '');

  await a.getByRole('button', { name: /^Release/ }).click();
  await expect(a.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await a.context().close();
  await b.context().close();
});

test('releasing with unsaved changes asks first, and Cancel keeps them', async ({ page }) => {
  await signInAsVisitor(page);
  await openLocations(page);
  await openFreeLocation(page, 2);
  await page.getByRole('button', { name: /^Modify/ }).click();
  const place = page.getByRole('textbox', { name: /Common place name/ });
  await place.fill('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Discard your changes?' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(place).toHaveValue('A change I have not saved');
  await page.getByRole('button', { name: /^Release/ }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
});

test('an address that is not a location is said to be not found', async ({ page }) => {
  await signInAsVisitor(page);
  await page.goto('/app/locations/00000000-0000-4000-8000-000000000000');
  await expect(page.getByRole('heading', { level: 1, name: 'Location not found' })).toBeVisible();
  await page.goto('/app/locations/not-an-id');
  await expect(page.getByRole('heading', { level: 1, name: 'Location not found' })).toBeVisible();
});
