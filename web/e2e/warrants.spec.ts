import { expect, test } from './test';
import { fillDateTime, signInAsVisitor, watchForErrors } from './helpers';

// The demo agency's nine synthetic warrants (Modules.Records.UI/Demo/DemoWarrants.cs), one of each case a reader meets:
// active and armed and dangerous, a capias pro fine kept locally, one served by Marcus Carter's arrest, one recalled,
// one sealed (which a visitor, a Supervisor, does not see), one overdue for validation, one with the state file clear
// pending, a courtesy warrant, and one located and held for pickup.

test('list the active warrants, search one by its number without it reaching the address, and open it', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Warrants', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Warrants' })).toBeVisible();
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toBeVisible();

  // The worklists are one filter, in the URL.
  const filters = page.getByRole('search', { name: 'Filter warrants' });
  await filters.getByRole('button', { name: /Needs$/ }).click();
  await page.getByRole('option', { name: 'Needs attention', exact: true }).click();
  await filters.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page).toHaveURL(/needs=attention/);
  await expect(rows.first()).toBeVisible();

  // A warrant number is sent in the POST body only, never in the URL (#342).
  await filters.getByRole('button', { name: /Needs$/ }).click();
  await page.getByRole('option', { name: 'Anything', exact: true }).click();
  await filters.getByRole('searchbox', { name: /Warrant #/ }).fill('w-25-03318');
  await filters.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(rows).toHaveCount(1);
  expect(page.url()).not.toContain('03318');
  await expect(rows.first()).toContainText('Armed and dangerous');

  // The warrant page: the status sentence first, the cautions before the facts.
  await rows.first().click();
  await expect(page.getByRole('heading', { level: 1, name: /^Warrant #\d+$/ })).toBeVisible();
  await expect(page.getByText(/confirm before acting/).first()).toBeVisible();
  await expect(page.getByRole('region', { name: 'Caution' })).toContainText('Armed and dangerous');
  await expect(page.getByRole('region', { name: 'Wanted person' })).toContainText('DOYLE, KEVIN');

  // Back restores the search from the history entry.
  await page.goBack();
  await expect(rows).toHaveCount(1);
  await expect(filters.getByRole('searchbox', { name: /Warrant #/ })).toHaveValue('w-25-03318');
  noErrors();
});

test('enter a warrant from the court’s paper, record an attempt, correct it under the lock, and withdraw the attempt', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/warrants');
  await page.getByRole('link', { name: /New warrant/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New warrant' })).toBeVisible();

  // A React Aria select's button reads its value, then its label.
  await page.getByRole('button', { name: /Type \(required\)$/ }).click();
  await page.getByRole('option').nth(1).click();
  const number = `E2E-${Date.now()}`;
  await page.getByRole('textbox', { name: /^Warrant #/ }).fill(number);
  await page.getByRole('textbox', { name: /^Issuing court/ }).fill('Plano Municipal Court');
  const iso = (d: Date) => d.toISOString().slice(0, 10);
  await page.getByLabel(/^Issued/).fill(iso(new Date(Date.now() - 3 * 86_400_000)));

  // A React Aria combobox opens its list on typing, not on a filled value.
  await page.getByRole('combobox', { name: 'Find the wanted person in the name index' }).focus();
  await page.keyboard.type('Simmons');
  await page
    .getByRole('option', { name: /Simmons/i })
    .first()
    .click();
  await page.getByRole('textbox', { name: /^Name as on the warrant/ }).fill('SIMMONS, TYLER');

  await page.getByRole('textbox', { name: /^Offense as written/ }).fill('Failure to appear');
  await page.getByRole('button', { name: /Level \(required\)$/ }).click();
  await page.getByRole('option', { name: 'Misdemeanor', exact: true }).click();
  await page.getByRole('button', { name: /Extradition \(required\)$/ }).click();
  await page.getByRole('option', { name: /^Full extradition/ }).click();

  await page.getByRole('button', { name: /Enter the warrant/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: /^Warrant #\d+$/ })).toBeVisible();
  await expect(page.getByText(number)).toBeVisible();
  await expect(page.getByText(/Entry not yet checked against the warrant/).first()).toBeVisible();

  // An attempt, recorded without the lock (D26).
  await page.getByRole('button', { name: 'Record a service attempt' }).click();
  const attempt = page.getByRole('dialog', { name: 'Record a service attempt' });
  // A fixed past time at midday: never in an hour the clocks skip or repeat, whatever day the test runs.
  const yesterday = new Date(Date.now() - 86_400_000).toISOString().slice(0, 10);
  await fillDateTime(attempt, 'When', `${yesterday}T12:00`);
  await attempt.getByRole('button', { name: /^Choose the result/ }).click();
  await page.getByRole('option').nth(1).click();
  const address = `${Date.now() % 10_000} Elm St`;
  await attempt.getByRole('textbox', { name: 'Address tried' }).fill(address);
  await attempt.getByRole('button', { name: 'Record a service attempt' }).click();
  await expect(page.getByText('Service attempt recorded.', { exact: true })).toBeVisible();
  await expect(page.getByRole('region', { name: 'History' })).toContainText(address);

  // Correct it under the lock: Modify, change the paper's location, Save.
  await page.getByRole('button', { name: /^Modify/ }).click();
  await page.getByRole('textbox', { name: 'Where the paper is' }).fill('Records unit, drawer 3');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText(/^Correction saved\./)).toBeVisible();
  await expect(page.getByText('Records unit, drawer 3')).toBeVisible();

  // Withdraw the attempt as recorded in error: it stays in the history, marked.
  await page.getByRole('button', { name: 'Withdraw an entry' }).click();
  const withdraw = page.getByRole('dialog', { name: 'Withdraw an entry' });
  await withdraw.getByRole('button', { name: /^Choose the entry/ }).click();
  await page
    .getByRole('option', { name: /^Service attempt/ })
    .first()
    .click();
  await withdraw.getByRole('textbox', { name: /^Why it is withdrawn/ }).fill('Recorded on the wrong warrant');
  await withdraw.getByRole('button', { name: 'Withdraw an entry' }).click();
  await expect(page.getByText('Entry withdrawn.', { exact: true })).toBeVisible();
  await expect(page.getByRole('region', { name: 'History' })).toContainText('Recorded on the wrong warrant');
  noErrors();
});

test('the validation worklist lists what is overdue, records a validation, and the validation is withdrawn', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/warrants/validation?within=0');
  await expect(page.getByRole('heading', { level: 1, name: 'Validation worklist' })).toBeVisible();
  // The seeded warrant entered in the state file long ago and never validated (DemoWarrants).
  const due = page.getByRole('list', { name: 'Warrants due for validation' });
  const row = due.getByRole('listitem').filter({ hasText: 'MTR-25-00222' });
  await expect(row).toContainText('(overdue)');
  await row.getByRole('button', { name: /^Validate warrant #/ }).click();
  const dialog = page.getByRole('dialog', { name: 'Record a validation' });
  await dialog.getByRole('textbox', { name: 'Name or office' }).fill('County clerk');
  await dialog.getByRole('button', { name: 'Record a validation' }).click();
  await expect(page.getByText(/^Validation of warrant #\d+ recorded\.$/)).toBeVisible();
  await expect(row).toHaveCount(0);

  // Withdrawn as recorded in error, the warrant is overdue again (and this test can run again on the same data).
  await page.getByRole('link', { name: 'All warrants' }).click();
  const filters = page.getByRole('search', { name: 'Filter warrants' });
  await filters.getByRole('searchbox', { name: /Warrant #/ }).fill('MTR-25-00222');
  await filters.getByRole('button', { name: 'Search', exact: true }).click();
  // The previous page of rows stays until the search answers: wait for the one searched.
  const found = page.locator('[role="row"][data-href]');
  await expect(found).toHaveCount(1);
  await expect(found.first()).toContainText('MTR-25-00222');
  await found.first().click();
  await expect(page.getByRole('region', { name: 'History' })).toContainText('County clerk');
  await page.getByRole('button', { name: 'Withdraw an entry' }).click();
  const withdraw = page.getByRole('dialog', { name: 'Withdraw an entry' });
  await withdraw.getByRole('button', { name: /^Choose the entry/ }).click();
  await page
    .getByRole('option', { name: /^Validation of / })
    .first()
    .click();
  await withdraw.getByRole('textbox', { name: /^Why it is withdrawn/ }).fill('Validated the wrong warrant');
  await withdraw.getByRole('button', { name: 'Withdraw an entry' }).click();
  await expect(page.getByText('Entry withdrawn.', { exact: true })).toBeVisible();
  await expect(page.getByText(/Validation overdue/).first()).toBeVisible();
  noErrors();
});
