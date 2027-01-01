import { readFileSync } from 'node:fs';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

// The custom report builder (roadmap 1.28, reports PR 8) on the seeded demo agency, without fixed counts, since other
// tests change the seeded records: a report built from the catalog runs only on Run, its figure lists the records it
// counted, it saves and shares with the agency, another visitor runs it as shared (and cannot change it), and a list of
// records exports. Each visitor is a Supervisor, who holds reports.build.

const choose = async (page: Page, label: RegExp, option: string) => {
  // In the page: the menu's groups are buttons too, and one is called Records.
  await page.getByRole('main').getByRole('button', { name: label }).click();
  await page.getByRole('option', { name: option, exact: true }).click();
};

test('a custom report is built, run, drilled into, saved and shared, and another visitor runs it', async ({
  page,
  browser,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/reports');
  await page.getByRole('link', { name: 'New custom report' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New custom report' })).toBeVisible();

  // Offenses by FBI category, as a bar chart: nothing runs until Run.
  await choose(page, /Records$/, 'Offenses');
  await choose(page, /Show as$/, 'Bar chart, with its table');
  await choose(page, /Rows$/, 'FBI category');
  // Not the year to date, which counts next to nothing in the demo's seeded reports in the first days of a year.
  await choose(page, /Period$/, 'Last 28 days');
  await expect(page.getByRole('table')).toHaveCount(0);
  await page.getByRole('button', { name: 'Run', exact: true }).click();
  const table = page.getByRole('table', { name: 'New custom report' });
  await expect(table).toBeVisible();
  await expect(page.getByText('Offenses by FBI category')).toBeVisible();

  // The total lists the rows it counted, as many as it says.
  const figure = table.getByRole('row', { name: /^Total/ }).getByRole('button', { name: /list the records counted/ });
  const counted = Number((await figure.innerText()).replace(/[^0-9]/g, ''));
  expect(counted).toBeGreaterThan(0);
  await figure.click();
  const rows = page.getByRole('grid', { name: /^Offenses: / }).locator('[role="row"][data-href]');
  await expect(rows).toHaveCount(Math.min(counted, 50));
  await expect(rows.first()).toHaveAttribute('data-href', /^\/app\/incidents\/[0-9a-f-]{36}$/);

  // Save, then share with the agency.
  const name = `Offenses by category ${Date.now()}`;
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  const save = page.getByRole('dialog', { name: 'Save the report' });
  await save.getByRole('textbox', { name: /Name/ }).fill(name);
  await save.getByRole('button', { name: 'Save new report' }).click();
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible();
  await expect(page.getByText(/It is private until you share it/)).toBeVisible();
  await expect(page).toHaveURL(/\/app\/reports\/saved\/[0-9a-f-]{36}$/);
  const address = page.url();
  await page.getByRole('button', { name: 'Share', exact: true }).click();
  const share = page.getByRole('dialog');
  await share.getByRole('button', { name: /Who may run it$/ }).click();
  await page.getByRole('option', { name: /With the agency/ }).click();
  await share.getByRole('button', { name: 'Save sharing' }).click();
  await expect(page.getByText('The sharing is saved.')).toBeVisible();

  // Another visitor finds it shared, runs it as it is, and may only copy it.
  const other = await browser.newContext();
  const theirs = await other.newPage();
  const theirErrors = watchForErrors(theirs);
  await signInAsVisitor(theirs);
  await theirs.goto('/app/reports');
  const shared = theirs.getByRole('region', { name: /^Shared with me/ });
  await shared.getByRole('link', { name }).click();
  await expect(theirs.getByRole('heading', { level: 1, name })).toBeVisible();
  await expect(theirs.getByText(/Shared with the agency/)).toBeVisible();
  await expect(theirs.getByRole('button', { name: 'Share', exact: true })).toHaveCount(0);
  await expect(theirs.getByRole('button', { name: 'Delete' })).toHaveCount(0);
  await expect(theirs.getByRole('button', { name: 'Save as' })).toBeVisible();
  await theirs.getByRole('button', { name: 'Run', exact: true }).click();
  await expect(theirs.getByRole('table', { name })).toBeVisible();
  theirErrors();
  await other.close();

  // The owner deletes it.
  await page.goto(address);
  await page.getByRole('button', { name: 'Delete' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete the report' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Reports' })).toBeVisible();
  await expect(page.getByText(`"${name}" was deleted.`)).toBeVisible();
  noErrors();
});

test('a list of records runs a page at a time and exports as a CSV', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/reports/builder');
  await choose(page, /Records$/, 'Arrests');
  await choose(page, /Show as$/, 'List of records');
  await page.getByRole('button', { name: 'Run', exact: true }).click();
  const grid = page.getByRole('grid', { name: 'New custom report' });
  await expect(grid.locator('[role="row"][data-href]').first()).toHaveAttribute(
    'data-href',
    /^\/app\/arrests\/[0-9a-f-]{36}$/,
  );
  const csv = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export to CSV' }).click();
  const exported = await csv;
  expect(exported.suggestedFilename()).toMatch(/\.csv$/);
  expect(readFileSync(await exported.path(), 'utf8')).toMatch(/AR-\d{4}-\d+/);
  noErrors();
});
