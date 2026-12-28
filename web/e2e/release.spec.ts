import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { focusInView, signInAsVisitor, watchForErrors } from './helpers';

// Records release (Documents/specs/1.19-records-release.md, "Testing Plan": log → basic information → issue by a second
// user → download; a preparer refused). Visitors are Supervisors; the demo seed gives that role release.prepare and
// release.issue (Modules.Records.UI/Demo/DemoRelease.cs), and the agency's default separation keeps a copy's preparer
// from issuing it. The taproom report (26-004530) concerns adults only, so its copy can be released.

async function chooseOption(page: Page, field: RegExp, option: string) {
  await page.getByRole('button', { name: field }).click();
  await page.getByRole('option', { name: option, exact: true }).click();
}

test('log a request, prepare its basic information, be refused as its preparer, and issue it as a second visitor', async ({
  page,
  browser,
}) => {
  // The preparer's issue is refused on purpose (422 release.separation).
  const noErrors = watchForErrors(page, [422]);
  await signInAsVisitor(page);
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Records requests' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Records requests' })).toBeVisible();
  // The seeded requests: both due soon.
  await expect(page.locator('[role="row"][data-href]').first()).toContainText('Due soon');

  // Log a request naming the taproom report. The requester's details travel in the body, never the address.
  await page.getByRole('link', { name: /Log a request/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Log a request' })).toBeVisible();
  await page.getByRole('textbox', { name: /^Requester/ }).fill('Quinn Example');
  await chooseOption(page, /Kind of requester/, 'News media');
  await chooseOption(page, /How it arrived/, 'E-mail');
  await page.getByRole('textbox', { name: /^What was asked for/ }).fill('Basic information on the bar fight report.');
  // Scrolled into view and focused first, then typed as a user does: fill() can scroll the page, and React Aria closes an
  // open list when the page scrolls (#478), so on a full run the option never showed.
  const incidents = page.getByRole('combobox', { name: /Incidents the request names/ });
  await focusInView(incidents);
  await page.keyboard.type('26-004530');
  await page.getByRole('option', { name: /Incident 26-004530/ }).click();
  await expect(page.getByRole('list', { name: 'Incidents named' })).toContainText('Incident 26-004530');
  await page.getByRole('button', { name: 'Log the request' }).click();
  await expect(page.getByRole('heading', { level: 1, name: /^R-\d{4}-\d{6}$/ })).toBeVisible();
  expect(page.url()).not.toContain('Quinn');
  await expect(page.getByText("Gov't Code 552.301(b)")).toBeVisible();
  const requestUrl = page.url();

  // Prepare the basic information: everything starts included but the description, which needs the review, and the
  // complainant's name, which needs a decision.
  await page.getByRole('button', { name: 'Prepare basic information' }).click();
  await expect(page.getByRole('heading', { level: 1, name: /^Copy 1 of R-/ })).toBeVisible();
  await expect(page.getByText(/This is the workbench, not the copy/)).toBeVisible();
  await page.getByRole('button', { name: 'Review and decide' }).click();
  // A React Aria checkbox: Space on the box, as from the keyboard.
  const reviewed = page.getByRole('checkbox', { name: /I have read this text/ });
  await reviewed.focus();
  await page.keyboard.press('Space');
  await expect(reviewed).toBeChecked();
  await page.getByRole('button', { name: 'Include, with the marked parts withheld' }).click();
  await expect(page.getByText('1 item still waits for a decision.')).toBeVisible();
  // The complainant's name is nobody's to print by default.
  const complainant = page.getByRole('listitem').filter({ hasText: 'Simmons, Tyler' });
  await complainant.getByRole('button', { name: 'Include', exact: true }).click();
  await expect(page.getByText('Every item is decided.')).toBeVisible();

  // The preparer may not issue it: the server refuses, and the screen says why in its words.
  await page.getByRole('button', { name: 'Issue the copy…' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Issue the copy' }).click();
  await expect(page.getByRole('alert').filter({ hasText: /prepared/i })).toBeVisible();
  const copyUrl = page.url();
  noErrors();

  // A second visitor, who did not prepare it, issues it and downloads the stored file.
  const other = await (await browser.newContext()).newPage();
  const otherErrors = watchForErrors(other);
  await signInAsVisitor(other);
  await other.goto(copyUrl);
  await other.getByRole('button', { name: 'Issue the copy…' }).click();
  await other.getByRole('alertdialog').getByRole('button', { name: 'Issue the copy' }).click();
  await expect(other.getByRole('heading', { level: 2, name: 'Issued' })).toBeVisible();
  await expect(other.getByText(/^P-\d{4}-\d{6}$/)).toBeVisible();
  const download = other.waitForEvent('download');
  await other.getByRole('button', { name: 'Download the issued copy (PDF)' }).click();
  expect((await download).suggestedFilename()).toMatch(/^R-\d{4}-\d{6}-1\.pdf$/);

  // The request lists the copy as issued.
  await other.goto(requestUrl);
  await expect(other.getByRole('link', { name: 'Copy 1: Basic information' })).toBeVisible();
  await expect(other.getByText('Release copy issued')).toBeVisible();
  otherErrors();
  await other.context().close();
});

test('the seeded copy shows the victim only by her pseudonym and the duty still owed', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/release');
  // The news outlet's request holds the copy the seeded clerk prepared. The queue orders by deadline and a holiday can move a
  // deadline, so the test opens each seeded request in turn and stays on the one that owes the pseudonym duties.
  const duties = page.getByRole('heading', { level: 2, name: 'Pseudonym duties outstanding' });
  const queueRows = page.locator('[role="row"][data-href]');
  await expect(queueRows.first()).toBeVisible();
  const rows = await queueRows.count();
  for (let i = 0; i < rows; i++) {
    await queueRows.nth(i).click();
    const found = await expect(duties)
      .toBeVisible({ timeout: 5000 })
      .then(
        () => true,
        () => false,
      );
    if (found) break;
    await page.goto('/app/release');
    await expect(queueRows.first()).toBeVisible();
  }
  await expect(page.getByRole('heading', { level: 2, name: 'Pseudonym duties outstanding' })).toBeVisible();
  await expect(page.getByText(/Prosecutor notified of the pseudonym/)).toBeVisible();
  await page.getByRole('link', { name: 'Copy 1: Basic information' }).click();
  await expect(page.getByText('Pseudonym on file').first()).toBeVisible();
  await page.getByRole('button', { name: 'Show the preview' }).click();
  const preview = page.getByRole('article', { name: 'Preview of the public copy' });
  await expect(preview).toContainText('[M.V.]');
  await expect(preview).not.toContainText('Venn');
  noErrors();
});

// Letters to the requester (Documents/specs/3.4-letters-and-fees.md): a letter is written on the request, made final
// with the tick that it was read, shown as not sent until somebody says it went, and only then recorded as the step.
test('write a nothing-found letter, make it final, and mark it sent', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/release/new');
  await page.getByRole('textbox', { name: /^Requester/ }).fill('Casey Lettertest');
  await chooseOption(page, /Kind of requester/, 'Member of the public');
  await chooseOption(page, /How it arrived/, 'E-mail');
  await page.getByRole('textbox', { name: /^What was asked for/ }).fill('Any report about a lost bicycle on Quarry Rd.');
  await page.getByRole('button', { name: 'Log the request' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Letters to the requester' })).toBeVisible();
  await expect(page.getByText('No letter written here yet.')).toBeVisible();

  await chooseOption(page, /Write a letter/, "Nothing found (Gov't Code 552.221(f))");
  await page.getByRole('button', { name: 'Start the draft' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Nothing found' })).toBeVisible();
  // The draft says its wording is not reviewed, and marks the statement the law fixes.
  await expect(page.getByText('Your attorney has not reviewed this wording')).toBeVisible();
  const preview = page.getByRole('region', { name: 'The letter as it will print' });
  await expect(preview).toContainText('Required statement');
  await expect(preview).toContainText('has no information responsive to your request');
  await expect(preview).toContainText('Casey Lettertest');

  // A demo visitor cannot sign a letter (a visitor is not a user of the agency), so the draft asks for its signer.
  await expect(page.getByText('Choose who signs the letter.')).toBeVisible();
  await chooseOption(page, /Signed by/, 'Jordan Pell');
  await page.getByRole('button', { name: 'Save the draft' }).click();
  await expect(preview).toContainText('Jordan Pell');

  await page.getByRole('button', { name: 'Make final' }).click();
  const final = page.getByRole('dialog', { name: 'Make the letter final' });
  // A React Aria checkbox: Space on the box, as from the keyboard.
  await final.getByRole('checkbox', { name: /I have read the letter as it prints/ }).focus();
  await page.keyboard.press('Space');
  await final.getByRole('button', { name: 'Make final' }).click();
  await expect(page.getByText(/nobody has recorded that it was sent/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Download the letter (PDF)' })).toBeVisible();

  await page.getByRole('button', { name: 'Mark sent' }).click();
  const sent = page.getByRole('dialog', { name: 'Mark the letter sent' });
  await sent.getByRole('button', { name: /Sent by/ }).click();
  await page.getByRole('option', { name: 'E-mail', exact: true }).click();
  await sent.getByRole('button', { name: 'Mark sent' }).click();
  await expect(page.getByText('The letter is marked sent, and the step is recorded on the request.')).toBeVisible();

  // Back on the request: the letter is sent, and its step is there with the letter's number.
  await page.getByRole('link', { name: /^R-\d{4}-\d{6}$/ }).click();
  const letters = page.getByRole('region', { name: 'Letters to the requester' });
  await expect(letters.getByText('Sent', { exact: true })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Steps' })).toContainText(/Letter R-\d{4}-\d{6}-L1/);
  noErrors();
});

// What a request costs (the same specification, part "Fees"): a small charge needs no letter. It is worked out from what
// was typed, told, paid and settled without leaving the page.
test('work out a small charge, tell the requester, and write down what was paid', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/release/new');
  await page.getByRole('textbox', { name: /^Requester/ }).fill('Casey Feetest');
  await chooseOption(page, /Kind of requester/, 'Member of the public');
  await chooseOption(page, /How it arrived/, 'E-mail');
  await page.getByRole('textbox', { name: /^What was asked for/ }).fill('A report about a lost bicycle on Quarry Rd.');
  await page.getByRole('button', { name: 'Log the request' }).click();

  const cost = page.getByRole('region', { name: 'What it costs' });
  await expect(cost.getByText('Nothing charged yet.')).toBeVisible();
  await cost.getByRole('button', { name: 'Final charge' }).click();
  await cost.getByRole('textbox', { name: /^Pages/ }).fill('12');
  await cost.getByRole('textbox', { name: /^Hours/ }).fill('0.5');
  await cost.getByRole('button', { name: 'Work it out' }).click();
  await expect(page.getByText('The final charge comes to $1.20.')).toBeVisible();
  // 50 pages or fewer: the labor is not charged, and the line says so.
  await expect(cost.getByRole('row', { name: /^Labor/ })).toContainText('$0.00');
  await expect(cost.getByRole('row', { name: /^Labor/ })).toContainText('552.261(a)');

  await cost.getByRole('button', { name: 'Requester told' }).click();
  const told = page.getByRole('dialog');
  await told.getByRole('button', { name: /How/ }).click();
  await page.getByRole('option', { name: 'In person', exact: true }).click();
  await told.getByRole('button', { name: 'Record it' }).click();
  await expect(cost.getByText('Still due')).toBeVisible();

  await cost.getByRole('button', { name: 'Write down a payment' }).click();
  const payment = page.getByRole('dialog', { name: 'Write down a payment' });
  await expect(payment.getByRole('textbox', { name: /^Amount/ })).toHaveValue('1.20');
  await payment.getByRole('button', { name: /How/ }).click();
  await page.getByRole('option', { name: 'Cash', exact: true }).click();
  await payment.getByRole('button', { name: 'Write it down' }).click();
  await expect(cost.getByRole('list', { name: 'Payments' })).toContainText('$1.20');
  await expect(cost.locator('dl')).toContainText('$0.00');
  noErrors();
});
