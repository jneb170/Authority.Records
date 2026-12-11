import { readFile } from 'node:fs/promises';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

// The NIBRS submissions screens (roadmap 1.15 PR 8) over the demo (Modules.Records.UI/Demo/DemoNibrsSubmissions.cs): the
// first NIBRS month is the earliest seeded incident's, the demo's Supervisor role, which visitors hold, has nibrs.submit,
// and one submission is seeded closed. The test prepares the agency's current month, downloads its file, records it as
// sent, and loads an Error Data Set it writes itself from the file it downloaded (fictional, as every demo record is; the
// product has no sample route, the owner's ruling of 10 December, #667 Q5): an error on one new report's Level 1 line,
// then the ending record. It then removes that response and withdraws the submission, so the shared demo's reports are due
// again and no other test meets them waiting at the state. Counts are not asserted: other visitors share the demo agency.

/** Positions of the Error Data Set record (NibrsResponseReader.ErrorDataSet, 146 characters), 1-based. */
const eds = {
  length: 146,
  year: [1, 4],
  month: [5, 2],
  recordNumber: [7, 7],
  actionType: [14, 1],
  ori: [15, 9],
  incidentNumber: [24, 12],
  segmentLevel: [36, 1],
  errorNumber: [47, 3],
  message: [62, 79],
} as const;

function record(fields: [readonly [number, number], string][]): string {
  const line = Array.from({ length: eds.length }, () => ' ');
  for (const [[start, width], value] of fields)
    for (let i = 0; i < Math.min(width, value.length); i++) line[start - 1 + i] = value[i] as string;
  return line.join('');
}

/**
 * An EDS for the downloaded file: error 074 (a fictional refusal) on the Level 1 line of a new incident report, one that is
 * no replacement (no D line carries its number), then the ending record.
 */
function errorDataSetFor(file: string): { content: string; incidentNumber: string } {
  const lines = file.split('\r\n').filter((l) => l.length > 0);
  // The segment header (NibrsSegmentLayouts.Header): level at 5, action at 6, month 7-8, year 9-12, ORI 17-25, DE 2 26-37.
  const at = (l: string, start: number, width: number) => l.slice(start - 1, start - 1 + width);
  const deleted = new Set(lines.filter((l) => at(l, 6, 1) === 'D').map((l) => at(l, 26, 12).trim()));
  const index = lines.findIndex(
    (l) => at(l, 5, 1) === '1' && at(l, 6, 1) === 'I' && !deleted.has(at(l, 26, 12).trim()),
  );
  if (index < 0) throw new Error('The downloaded file holds no new incident report.');
  const line = lines[index] as string;
  const [month, year, ori, number] = [at(line, 7, 2), at(line, 9, 4), at(line, 17, 9), at(line, 26, 12).trim()];
  const error = record([
    [eds.year, year],
    [eds.month, month],
    [eds.recordNumber, String(index + 1).padStart(7, '0')],
    [eds.actionType, 'I'],
    [eds.ori, ori],
    [eds.incidentNumber, number],
    [eds.segmentLevel, '1'],
    [eds.errorNumber, '074'],
    [eds.message, 'FICTIONAL ERROR WRITTEN BY THE END-TO-END TEST'],
  ]);
  const ending = record([
    [eds.year, year],
    [eds.month, month],
    [eds.ori, '999999999'],
  ]);
  return { content: `${error}\r\n${ending}\r\n`, incidentNumber: number };
}

async function openSubmissions(page: Page) {
  await page
    .getByRole('navigation', { name: 'Primary' })
    .getByRole('link', { name: 'NIBRS submissions', exact: true })
    .click();
  await expect(page.getByRole('heading', { level: 1, name: 'NIBRS submissions' })).toBeVisible();
}

test('the seeded closed submission shows its responses and the state’s answer', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await openSubmissions(page);
  // The closed one by its status badge, beside its link: a visitor's own may be listed first.
  await page.locator('xpath=//span[normalize-space()="Closed"]/preceding-sibling::a[1]').first().click();
  await expect(page.getByRole('heading', { level: 1, name: /, submission \d+$/ })).toBeVisible();
  await expect(page.getByText(/every report in it has an outcome/)).toBeVisible();
  const responses = page.getByRole('region', { name: 'Responses' });
  await expect(responses.getByText('Error Data Set')).toBeVisible();
  await expect(responses.getByText('Warning Data Set')).toBeVisible();
  // The citation the state rejected (error 720), with its number and message.
  await page
    .getByRole('combobox', { name: /Outcome/ })
    .or(page.getByRole('button', { name: /Outcome/ }))
    .first()
    .click();
  await page.getByRole('option', { name: 'Rejected' }).click();
  await expect(page).toHaveURL(/outcome=Rejected/);
  await expect(page.getByText(/^Error 720/).first()).toBeVisible();
  noErrors();
});

test('a visitor prepares the month, downloads the file, records it sent and loads the state’s answer', async ({
  page,
}) => {
  test.setTimeout(120_000);
  // A 422 when the response also fits a submission of the month another run withdrew, until it is confirmed.
  const noErrors = watchForErrors(page, [422]);
  await signInAsVisitor(page);
  await openSubmissions(page);

  // The agency's current month heads the list; Prepare shows what it would take.
  const current = page.getByRole('listitem').filter({ hasText: 'Current month' });
  await current.getByRole('button', { name: /^Prepare / }).click();
  const prepare = page.getByRole('dialog', { name: /^Prepare / });
  await expect(prepare.getByText('New incident reports (Group A)')).toBeVisible();
  await prepare.getByRole('button', { name: 'Prepare', exact: true }).click();

  // Its page, read again until it is prepared.
  await expect(page).toHaveURL(/\/app\/nibrs\/submissions\/[0-9a-f-]{36}/);
  await expect(page.getByText('Ready to download')).toBeVisible({ timeout: 60_000 });
  await expect(page.getByRole('heading', { name: 'Its reports' })).toBeVisible();

  const [download] = await Promise.all([
    page.waitForEvent('download'),
    page.getByRole('button', { name: 'Download file' }).click(),
  ]);
  const file = await readFile(await download.path(), 'ascii');
  await expect(page.getByText('Downloaded, not recorded as sent')).toBeVisible();

  await page.getByRole('button', { name: 'Record as sent' }).click();
  const sent = page.getByRole('dialog', { name: 'Record as sent' });
  await sent.getByRole('textbox', { name: "State's reference" }).fill('E2E-1');
  await sent.getByRole('button', { name: 'Record as sent' }).click();
  await expect(page.getByText(/Recorded as sent\./)).toBeVisible();
  await expect(page.getByText('Awaiting the state', { exact: true }).first()).toBeVisible();

  // The state's answer, written here from the file downloaded.
  const { content, incidentNumber } = errorDataSetFor(file);
  await page.getByRole('button', { name: 'Load response' }).click();
  const load = page.getByRole('dialog', { name: 'Load a response' });
  await load.locator('input[type="file"]').setInputFiles({
    name: 'eds-e2e.txt',
    mimeType: 'text/plain',
    buffer: Buffer.from(content, 'ascii'),
  });
  await expect(load.getByText('Chosen: eds-e2e.txt')).toBeVisible();
  await load.getByRole('button', { name: 'Load response' }).click();
  // A response that also fits another submission of the month is loaded once the clerk says it is this one's.
  // (a submission of the month withdrawn earlier, by another run on the same demo, holds the same numbers).
  const confirm = load.getByRole('checkbox', { name: "This response is this submission's" });
  const loaded = page.getByText(
    /Loaded eds-e2e\.txt: an Error Data Set of 2 lines with its ending record; 1 matched, 1 rejected/,
  );
  await expect(loaded.or(confirm)).toBeVisible();
  if (await confirm.isVisible()) {
    // A React Aria checkbox: Space on the box, as from the keyboard.
    await confirm.focus();
    await page.keyboard.press('Space');
    await expect(confirm).toBeChecked();
    await load.getByRole('button', { name: 'Load response' }).click();
  }
  await expect(loaded).toBeVisible();

  // The report it names is rejected, with the state's number and message; the rest may now be accepted.
  const rejected = page.getByRole('listitem').filter({ hasText: incidentNumber }).first();
  await expect(rejected.getByText('Rejected', { exact: true })).toBeVisible();
  await expect(rejected.getByText(/Error 074, Level 1/)).toBeVisible();
  await expect(rejected.getByText(/FICTIONAL ERROR WRITTEN BY THE END-TO-END TEST/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Accept the rest' })).toBeVisible();

  // Put the demo back: remove the response (its rejection reached no report), then withdraw the submission.
  await page.getByRole('button', { name: 'Remove eds-e2e.txt' }).click();
  await page
    .getByRole('alertdialog', { name: 'Remove eds-e2e.txt?' })
    .getByRole('button', { name: 'Remove response' })
    .click();
  await expect(page.getByText(/Removed eds-e2e\.txt\./)).toBeVisible();
  await page.getByRole('button', { name: 'Withdraw' }).click();
  await page
    .getByRole('alertdialog', { name: 'Withdraw this submission?' })
    .getByRole('button', { name: 'Withdraw' })
    .click();
  await expect(page.getByText('Withdrawn. Its reports are due again.')).toBeVisible();
  noErrors();
});
