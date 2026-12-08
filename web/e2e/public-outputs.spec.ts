import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

// Public outputs (Documents/specs/1.21-reports.md, D37 to D43, "Testing Plan"): prepare a media blotter, be kept from
// issuing it as its preparer, issue it as a second visitor, find it issued with its file, and prepare a correction of it.
// Visitors are Supervisors; the demo seed gives that role reports.public and the restricted permissions agency-wide, and
// names it among the agency's preparers (Modules.Records.UI/Demo/DemoPublicOutputs.cs). The agency's default separation
// keeps an output's preparer from issuing it. A day long before the demo's records prints nothing, so nothing on it is
// held and nothing changes it between prepare and issue.
const day = '2020-01-06';

test('prepare a blotter, issue it as a second visitor, and prepare a correction of it', async ({ page, browser }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Public outputs' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Public outputs' })).toBeVisible();
  await page.getByRole('link', { name: 'Media blotter' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Prepare the media blotter' })).toBeVisible();
  await page.getByLabel(/^Day/).fill(day);
  await page.getByRole('button', { name: 'Prepare' }).click();

  await expect(page.getByRole('heading', { level: 1, name: 'Media blotter, Jan 6, 2020' })).toBeVisible();
  await expect(page.getByText('No report was approved, and no custodial arrest made, that day.')).toBeVisible();
  // Its preparer is not offered Issue: the server says another person issues it.
  await expect(page.getByText(/You may not issue it/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Issue' })).toHaveCount(0);
  const preparedUrl = page.url();
  noErrors();

  // A second visitor reads it, issues it after the question, and finds it issued with its stored file.
  const other = await (await browser.newContext()).newPage();
  const otherErrors = watchForErrors(other);
  await signInAsVisitor(other);
  await other.goto(preparedUrl);
  await expect(other.getByRole('heading', { level: 1, name: 'Media blotter, Jan 6, 2020' })).toBeVisible();
  await other.getByRole('button', { name: 'Issue' }).click();
  await other.getByRole('alertdialog', { name: 'Issue this output?' }).getByRole('button', { name: 'Issue' }).click();
  await expect(other.getByRole('heading', { level: 1, name: 'Public outputs' })).toBeVisible();
  const notice = other.getByRole('status').filter({ hasText: /^Issued as P-\d{4}-\d{6}/ });
  await expect(notice).toBeVisible();
  const number = /P-\d{4}-\d{6}/.exec((await notice.textContent()) ?? '')?.[0] ?? '';
  const issuedRow = other.getByRole('grid', { name: 'Issued' }).getByRole('row', { name: new RegExp(`^${number}`) });
  await expect(issuedRow).toContainText('Media blotter, Jan 6, 2020');
  const download = other.waitForEvent('download');
  await issuedRow.getByRole('button', { name: 'Download' }).click();
  expect((await download).suggestedFilename()).toMatch(/\.pdf$/);

  // A correction starts from the same day.
  await issuedRow.getByRole('link', { name: /Prepare a correction/ }).click();
  await expect(other.getByRole('heading', { level: 1, name: 'Prepare the media blotter' })).toBeVisible();
  await expect(other.getByLabel(/^Day/)).toHaveValue(day);
  otherErrors();
  await other.context().close();
});

// A year no test writes a report into: a draft report holds its year open, so no statistics are prepared for it
// (PublicPeriods), and incident-create.spec.ts leaves a draft that occurred at a time it varies from 2020 to 2024.
const statisticsYear = '2019';

test('prepare a table of public statistics for a year that has ended', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto(`/app/reports/public/statistics?table=offenses-by-month&period=Year&start=${statisticsYear}-01-01`);
  await expect(page.getByRole('heading', { level: 1, name: 'Prepare public statistics' })).toBeVisible();
  await expect(page.getByRole('button', { name: /Period/ })).toContainText(statisticsYear);
  await page.getByRole('button', { name: 'Prepare' }).click();
  await expect(
    page.getByRole('heading', { level: 1, name: `Offenses by category and month, ${statisticsYear}` }),
  ).toBeVisible();
  const table = page.getByRole('table', { name: 'Offenses by category and month' });
  await expect(table).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: 'How this table counts' })).toBeVisible();
  noErrors();
});
