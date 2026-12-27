// The case screens (Documents/specs/web-cases.md), read only: the queues and the case page. These tests change no case:
// the demo seeds few cases in each state, and a test that used one up would fail on its retry and on every later run.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openFreeIncident, signInAsVisitor, watchForErrors } from './helpers';

async function openCases(page: Page) {
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Cases' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Cases' })).toBeVisible();
}

test('the queues: a tab chosen from the counts, tabs opened from the keyboard, the search kept out of the URL', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openCases(page);

  // Without a tab in the address the page picks one from the counts, and leaves the address alone.
  await expect(page.getByRole('tab', { selected: true })).toBeVisible();
  await expect(page).not.toHaveURL(/queue=/);

  // The arrows move between tabs without opening each one; Enter opens one.
  const open = page.getByRole('tab', { name: /^All open \d+/ });
  await open.click();
  await expect(page).toHaveURL(/queue=open/);
  await open.press('ArrowRight');
  await expect(page.getByRole('tab', { name: /^Overdue \d+/ })).toBeFocused();
  await expect(page).toHaveURL(/queue=open/);
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/queue=overdue/);

  // A typed search goes in the request body, never in the address.
  await page.getByRole('tab', { name: /^All open \d+/ }).click();
  await expect(page.locator('[role="row"][data-href]').first()).toBeVisible();
  await page.getByRole('searchbox', { name: 'Case number or summary' }).fill('Brass Finch');
  const searched = page.waitForRequest(
    (r) =>
      r.url().endsWith('/api/v1/cases/search') && r.method() === 'POST' && (r.postData() ?? '').includes('Brass Finch'),
  );
  await page.getByRole('button', { name: 'Search' }).click();
  await searched;
  // Every row left is a match: a search that did nothing would leave the other open cases on screen.
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.filter({ hasNotText: 'Brass Finch' })).toHaveCount(0);
  await expect(rows.first()).toContainText('Brass Finch');
  await expect(page).not.toHaveURL(/Brass Finch/);
  noErrors();
});

test('the case page: a seeded case read from its queue row, with its filing and its arrest', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openCases(page);
  await page.getByRole('tab', { name: /^All open \d+/ }).click();
  await page.getByRole('searchbox', { name: 'Case number or summary' }).fill('26-004530');
  await page.getByRole('button', { name: 'Search' }).click();
  await page.locator('[role="row"][data-href]').filter({ hasText: '26-004530' }).first().click();

  await expect(page.getByRole('heading', { level: 1, name: 'Case 26-004530' })).toBeVisible();
  await expect(page).toHaveURL(/\/app\/cases\/[0-9a-f-]{36}$/);
  for (const section of [
    'Solvability',
    'Tasks',
    'Activity log',
    'Report and supplements',
    'Prosecutor filing',
    'History',
  ])
    await expect(page.getByRole('heading', { level: 2, name: section })).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: 'Arrests on the incident' })).toBeVisible();
  await expect(page.getByText(/^Filing 1/)).toBeVisible();

  // The arrest opens in this app.
  await page
    .getByRole('link', { name: /^Arrest / })
    .first()
    .click();
  await expect(page).toHaveURL(/\/app\/arrests\/[0-9a-f-]{36}/);
  noErrors();
});

test('a case addressed by an incident that does not exist is "Page not found"', async ({ page }) => {
  const noErrors = watchForErrors(page, [404]);
  await signInAsVisitor(page);
  await page.goto('/app/cases/by-incident/987654321');
  await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
  noErrors();
});

test('the incident screen shows its case in the Record aside and links to the case page', async ({ page }) => {
  const noErrors = watchForErrors(page, [404]);
  await signInAsVisitor(page);
  await openFreeIncident(page, 0);

  // A visitor is a Supervisor: the card is there, and says one of the three things a report can be in (no case on a
  // Draft, none yet, or the case with its way in). Nothing here changes the incident or its case.
  const card = page.getByRole('complementary').getByRole('region', { name: 'Case' });
  await expect(card).toBeVisible();
  const link = card.getByRole('link', { name: 'Open case file' });
  await expect(link.or(card.getByText(/No case/))).toBeVisible();
  if (await link.isVisible()) {
    await link.click();
    await expect(page).toHaveURL(/\/app\/cases\/[0-9a-f-]{36}$/);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  }
  noErrors();
});
