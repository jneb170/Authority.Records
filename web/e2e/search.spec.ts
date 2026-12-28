// Search all records (roadmap 1.14): one box finds a seeded report by its number, a vehicle by its plate and a person by
// "Last, First", each row opening the record; the stalking victim's true name comes with the pseudonym beside it for the
// visitor (a Supervisor, who holds records.pseudonym; DemoRelease.cs); the term is never in an address; and a search is
// sent only when the user asks (A7), not again when the window loses and regains focus or on Back.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

function countSearches(page: Page) {
  const count = { sent: 0 };
  page.on('request', (r) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname === '/api/v1/search') count.sent += 1;
  });
  return count;
}

async function searchFor(page: Page, term: string) {
  const box = page.getByRole('searchbox', { name: 'Search for' });
  await box.fill(term);
  await box.press('Enter');
}

test('finds a report by number, a vehicle by plate and a person by name, and opens one', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/search');
  await expect(page.getByRole('heading', { level: 1, name: 'Search' })).toBeVisible();

  // The car break-in (DemoProperty.cs).
  await searchFor(page, '26-004583');
  const incidents = page.getByRole('region', { name: /^Incidents,/ });
  await expect(incidents.getByRole('link', { name: '26-004583' })).toBeVisible();

  // The stolen pickup's plate (DemoVehicles.cs).
  await searchFor(page, 'BXR4518');
  await expect(
    page
      .getByRole('region', { name: /^Vehicles,/ })
      .getByRole('link')
      .first(),
  ).toBeVisible();

  // The stalking victim (DemoRelease.cs): the visitor holds records.pseudonym, so sees the true name with "M.V.".
  await searchFor(page, 'Venn, Marisol');
  const persons = page.getByRole('region', { name: /^Persons,/ });
  const victim = persons.getByRole('listitem').filter({ hasText: /Venn, Marisol/ });
  await expect(victim.getByText(/use M\.V\. on anything that leaves/)).toBeVisible();
  for (const term of ['004583', 'BXR4518', 'Venn', 'Marisol']) expect(page.url()).not.toContain(term);

  await victim.getByRole('link', { name: /Venn, Marisol/ }).click();
  await expect(page).toHaveURL(/\/app\/names\/[0-9a-f-]{36}$/);
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Venn');
  noErrors();
});

// 1.14 PR 6: an organization is found by another form of its name (the legal-form word left out) and by a trade name of
// several words, and its row says its type and whether it closed (DemoOrganizations.cs: Cottonbell Pharmacy, and the video store that closed last year).
test('finds an organization by another form of its name, with its type and the day it closed', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/search');

  await searchFor(page, 'Cottonbell Pharmacy Company');
  const organizations = page.getByRole('region', { name: /^Organizations,/ });
  await expect(organizations.getByRole('link', { name: 'Cottonbell Pharmacy', exact: true })).toBeVisible();
  // Its trade name of two words, typed whole.
  await searchFor(page, 'Cottonbell Drugs');
  await expect(organizations.getByRole('link', { name: 'Cottonbell Pharmacy', exact: true })).toBeVisible();

  await searchFor(page, 'Downtown Plano Video');
  const store = page
    .getByRole('region', { name: /^Organizations,/ })
    .getByRole('listitem')
    .filter({ hasText: 'Downtown Plano Video' });
  await expect(store.getByText('Business', { exact: true })).toBeVisible();
  await expect(store.getByText(/^Closed on [A-Z][a-z]{2} \d{1,2}, \d{4}$/)).toBeVisible();
  noErrors();
});

test('sends a search only when asked: not on focus, not on Back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const searches = countSearches(page);
  await page.goto('/app/search');
  await searchFor(page, '26-004583');
  const link = page.getByRole('region', { name: /^Incidents,/ }).getByRole('link', { name: '26-004583' });
  await expect(link).toBeVisible();
  expect(searches.sent).toBe(1);

  // The window loses and regains focus: every other query may refetch, the search does not.
  await page.evaluate(() => {
    window.dispatchEvent(new Event('blur'));
    window.dispatchEvent(new Event('visibilitychange'));
    window.dispatchEvent(new Event('focus'));
  });
  await page.waitForLoadState('networkidle');
  expect(searches.sent).toBe(1);

  // Open the result, then Back: the results still in memory, with no search sent.
  await link.click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}$/);
  await page.goBack();
  await expect(link).toBeVisible();
  await expect(page.getByRole('searchbox', { name: 'Search for' })).toHaveValue('26-004583');
  await page.waitForLoadState('networkidle');
  expect(searches.sent).toBe(1);
  expect(page.url()).not.toContain('004583');
  noErrors();
});

test('Ctrl+K searches all records for what is typed', async ({ page, isMobile }) => {
  test.skip(isMobile, 'a keyboard shortcut');
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.keyboard.press('Control+K');
  const box = page.getByRole('combobox', { name: /Go to a screen/ });
  await box.fill('BXR4518');
  const item = page.getByRole('option', { name: 'Search all records for “BXR4518”' });
  await expect(item).toBeVisible();
  await item.click();
  await expect(page.getByRole('heading', { level: 1, name: 'Search' })).toBeVisible();
  await expect(
    page
      .getByRole('region', { name: /^Vehicles,/ })
      .getByRole('link')
      .first(),
  ).toBeVisible();
  await expect(page.getByRole('searchbox', { name: 'Search for' })).toHaveValue('BXR4518');
  expect(page.url()).not.toContain('BXR4518');
  noErrors();
});
