// The case's steps (Documents/specs/web-cases.md, "Steps"). Each test makes its own incident and opens its report,
// which opens its case, so no seeded case is used up: the demo seeds few cases in each state, and a test that changed
// one would fail on its retry and on every later run.
import type { Browser, Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

async function headers(page: Page): Promise<Record<string, string>> {
  const t = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [t.headerName]: t.requestToken };
}

async function ok(response: { status(): number; text(): Promise<string> }, expected: number[] = [200, 201, 204]) {
  const body = await response.text();
  expect(expected, `${response.status()} ${body}`).toContain(response.status());
  return body ? (JSON.parse(body) as unknown) : undefined;
}

/**
 * A report of this test's own, opened through the API the way its author would: the fields the demo agency requires
 * (occurred on, a location, a narrative), then submitted and approved at once, which the demo allows a supervisor
 * author. Opening it opens its case, which waits to be screened (the agency's intake). Answers the case's id.
 */
async function newCase(
  page: Page,
  label: string,
  options: { arrest?: boolean } = {},
): Promise<{ caseId: string; recordNumber: number }> {
  const h = await headers(page);
  const created = (await ok(
    await page.request.post('/api/v1/incidents', {
      headers: h,
      data: { incidentNum: '', localNum: '', cfsNum: '', description: `Case steps e2e: ${label}` },
    }),
  )) as { id: string; recordNumber: number; version: string; details: { incidentNum: string } };
  const locations = (await ok(await page.request.get('/api/v1/locations?PageSize=1'))) as {
    items?: { id: string }[];
  };
  const locationId = locations.items?.[0]?.id;
  expect(locationId, 'a seeded location').toBeTruthy();
  await ok(
    await page.request.put(`/api/v1/incidents/${created.id}`, {
      headers: h,
      data: {
        // The save replaces every field: the number the create generated goes back as it is.
        incidentNum: created.details.incidentNum,
        expectedVersion: created.version,
        localNum: '',
        cfsNum: '',
        description: `Case steps e2e: ${label}`,
        locationId,
        occurredOn: new Date(Date.now() - 3_600_000).toISOString(),
      },
    }),
  );
  await ok(
    await page.request.post(`/api/v1/incidents/${created.id}/narratives`, {
      headers: h,
      data: { title: 'Initial report', content: `Written by the case steps e2e test (${label}).` },
    }),
  );
  await ok(
    await page.request.post(`/api/v1/incidents/${created.id}/review/submit`, {
      headers: h,
      data: { approveNow: true },
    }),
  );
  if (options.arrest) {
    // An adult of the test's own, arrested on its incident: the defendant a filing can name. Not a seeded person, who
    // could be a juvenile or restricted and change what the filing offers.
    const person = (await ok(
      await page.request.post('/api/v1/names', {
        headers: h,
        data: {
          nameType: 'Person',
          lastOrBusinessName: `Filer${Date.now()}`,
          firstName: 'Casey',
          dateOfBirth: '1990-04-12',
          notDuplicateReason: 'A person made by the case steps e2e test.',
        },
      }),
    )) as { name: { id: string } | null };
    expect(person.name?.id, 'the new person').toBeTruthy();
    await ok(
      await page.request.post('/api/v1/arrests', {
        headers: h,
        data: {
          nameId: person.name?.id,
          arrestedAt: '2026-11-20T14:30:00',
          incidentRecordNumbers: [created.recordNumber],
          primaryIncidentId: created.id,
        },
      }),
    );
  }
  // The case opens in the same save as the report; its read model follows at once (in-process dispatch).
  let caseId = '';
  await expect
    .poll(async () => {
      const r = await page.request.get(`/api/v1/incidents/by-number/${created.recordNumber}/case`);
      if (r.status() !== 200) return '';
      caseId = ((await r.json()) as { summary: { id: string } }).summary.id;
      return caseId;
    })
    .not.toBe('');
  return { caseId, recordNumber: created.recordNumber };
}

const form = (page: Page, name: string) => page.getByRole('form', { name });
const toolbar = (page: Page) => page.getByRole('toolbar', { name: 'Case actions' });

async function choose(page: Page, field: RegExp, option: RegExp | string) {
  await page.getByRole('button', { name: field }).click();
  await page.getByRole('option', { name: option }).click();
}

/**
 * A second supervisor: the agency's administrator, who holds case.supervise. Not a second visitor: where the demo
 * signs every visitor in as the one shared demo account (the local demo does), a second visitor would be the same
 * user, the requester, whom separation of duties keeps from deciding.
 */
async function secondSupervisor(browser: Browser) {
  const other = await (await browser.newContext()).newPage();
  await signInAsAdmin(other);
  return other;
}

test('a supervisor screens a new case in to themselves and moves it between statuses', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'screen in');
  await page.goto(`/app/cases/${caseId}`);
  await expect(page.getByText('Waiting for a decision')).toBeVisible();

  await toolbar(page).getByRole('button', { name: 'Screen in' }).click();
  // The form's first field takes the focus.
  await expect(page.getByRole('button', { name: /Investigator/ })).toBeFocused();
  await choose(page, /Investigator/, /\(you/);
  await form(page, 'Screen in').getByRole('button', { name: 'Screen in' }).click();
  await expect(page.locator(':focus')).toContainText('Screened in and assigned.');
  await expect(page.getByRole('region', { name: 'Case summary' })).toContainText('Active');

  await toolbar(page).getByRole('button', { name: 'Change status' }).click();
  await choose(page, /New status/, 'Pending: lab');
  await form(page, 'Change status').getByRole('button', { name: 'Change status' }).click();
  await expect(page.locator(':focus')).toContainText('Status changed to Pending: lab.');
  noErrors();
});

test('the investigator asks to close, another supervisor returns it, then approves it asked again', async ({
  page,
  browser,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'approval');
  await page.goto(`/app/cases/${caseId}`);
  await toolbar(page).getByRole('button', { name: 'Screen in' }).click();
  await choose(page, /Investigator/, /\(you/);
  await form(page, 'Screen in').getByRole('button', { name: 'Screen in' }).click();
  await expect(page.locator(':focus')).toContainText('Screened in and assigned.');

  // The case's own investigator asks, supervisor or not: the agency does not let investigators approve their own.
  await toolbar(page).getByRole('button', { name: 'Ask to close' }).click();
  await choose(page, /Disposition/, 'Unfounded');
  await form(page, 'Ask to close')
    .getByRole('textbox', { name: /Explanation/ })
    .fill('No offense occurred.');
  await form(page, 'Ask to close').getByRole('button', { name: 'Send for approval' }).click();
  await expect(page.locator(':focus')).toContainText('Closure sent for approval.');
  await expect(toolbar(page).getByRole('button', { name: 'Approve closure' })).toHaveCount(0);

  const reviewer = await secondSupervisor(browser);
  const reviewerErrors = watchForErrors(reviewer);
  await reviewer.goto(`/app/cases/${caseId}`);
  await toolbar(reviewer).getByRole('button', { name: 'Return request' }).click();
  await form(reviewer, 'Return request')
    .getByRole('textbox', { name: /What still has to be done/ })
    .fill('Interview the neighbour first.');
  await form(reviewer, 'Return request').getByRole('button', { name: 'Return to investigator' }).click();
  await expect(reviewer.locator(':focus')).toContainText('Request returned');

  await page.reload();
  await expect(page.getByRole('region', { name: 'Request returned' })).toContainText('Interview the neighbour first.');
  await toolbar(page).getByRole('button', { name: 'Ask to close' }).click();
  // Asking again starts from what was asked before.
  await expect(form(page, 'Ask to close').getByRole('textbox', { name: /Explanation/ })).toHaveValue(
    'No offense occurred.',
  );
  await form(page, 'Ask to close').getByRole('button', { name: 'Send for approval' }).click();
  await expect(page.locator(':focus')).toContainText('Closure sent for approval.');

  await reviewer.reload();
  await toolbar(reviewer).getByRole('button', { name: 'Approve closure' }).click();
  await form(reviewer, 'Approve closure').getByRole('button', { name: 'Approve closure' }).click();
  await expect(reviewer.locator(':focus')).toContainText('Closure approved. The case is closed.');
  await expect(toolbar(reviewer).getByRole('button', { name: 'Reopen' })).toBeVisible();
  reviewerErrors();
  noErrors();
  await reviewer.context().close();
});

test('the work log: activity logged and struck, a task assigned and done, the factors, a supplement', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'work log');
  await page.goto(`/app/cases/${caseId}`);
  await toolbar(page).getByRole('button', { name: 'Screen in' }).click();
  await choose(page, /Investigator/, /\(you/);
  await form(page, 'Screen in').getByRole('button', { name: 'Screen in' }).click();
  await expect(page.locator(':focus')).toContainText('Screened in and assigned.');

  // Log an activity, done now on the agency's clock.
  await toolbar(page).getByRole('button', { name: 'Log activity' }).click();
  await choose(page, /Activity \(required\)/, 'Neighborhood canvass');
  await form(page, 'Log activity')
    .getByRole('textbox', { name: /Summary/ })
    .fill('Knocked on six doors; no video.');
  await form(page, 'Log activity').getByRole('button', { name: 'Log activity' }).click();
  await expect(page.locator(':focus')).toContainText('Activity logged.');
  const log = page.getByRole('list', { name: 'Activity entries' });
  await expect(log).toContainText('Knocked on six doors; no video.');

  // Strike it: it stays, marked struck.
  await log.getByRole('button', { name: 'Strike: Neighborhood canvass' }).click();
  await page
    .getByRole('form', { name: 'Strike: Neighborhood canvass' })
    .getByRole('textbox')
    .fill('Logged on the wrong case.');
  await page
    .getByRole('form', { name: 'Strike: Neighborhood canvass' })
    .getByRole('button', { name: 'Strike entry' })
    .click();
  await expect(page.locator(':focus')).toContainText('Entry struck.');
  await expect(log).toContainText('Struck');
  await expect(log).toContainText('Logged on the wrong case.');

  // A task for the user, then done: the work is logged.
  await toolbar(page).getByRole('button', { name: 'Assign task' }).click();
  await choose(page, /Task \(required\)/, 'Records request or subpoena');
  await form(page, 'Assign task')
    .getByRole('textbox', { name: /What to do/ })
    .fill('Ask the bank for the statements.');
  await form(page, 'Assign task').getByRole('button', { name: 'Assign task' }).click();
  await expect(page.locator(':focus')).toContainText('Task added to your list.');
  const tasks = page.getByRole('list', { name: 'Open tasks' });
  await tasks.getByRole('button', { name: 'Done: Records request or subpoena' }).click();
  const done = page.getByRole('form', { name: 'Done: Records request or subpoena' });
  await done.getByRole('textbox', { name: /What was done/ }).fill('Statements received.');
  await done.getByRole('button', { name: 'Mark done and log it' }).click();
  await expect(page.locator(':focus')).toContainText('Task done.');
  await expect(log).toContainText('Statements received.');

  // The solvability factors.
  await page.getByRole('button', { name: 'Record factors' }).click();
  // A React Aria checkbox: its label is the hit area, as for a mouse user; Space works on the box from the keyboard.
  const witness = page.getByRole('checkbox', { name: /A witness to the offense/ });
  await expect(witness).toBeFocused();
  await expect(witness).not.toBeChecked();
  await page.keyboard.press('Space');
  await expect(witness).toBeChecked();
  await page.getByRole('button', { name: 'Save factors' }).click();
  await expect(page.locator(':focus')).toContainText('Solvability recorded: 1 factor.');

  // A supplement, written without the incident's lock.
  const supplements = page.getByRole('form', { name: 'Write supplement' });
  await expect(supplements.getByRole('textbox', { name: /^Title/ })).toHaveValue('Follow-up supplement');
  await supplements.getByRole('textbox', { name: /^Narrative/ }).fill('Bank statements show the card used twice.');
  await supplements.getByRole('button', { name: 'Write supplement' }).click();
  const written = page
    .getByRole('list', { name: 'Narratives' })
    .getByRole('listitem')
    .filter({ hasText: 'Bank statements show the card used twice.' });
  await expect(written).toHaveCount(1);
  await expect(written).toContainText('Supplement');
  noErrors();
});

test('a supplement written on the case is submitted, returned with what to fix, and approved by another supervisor', async ({
  page,
  browser,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'supplement review');
  await page.goto(`/app/cases/${caseId}`);
  await toolbar(page).getByRole('button', { name: 'Screen in' }).click();
  await choose(page, /Investigator/, /\(you/);
  await form(page, 'Screen in').getByRole('button', { name: 'Screen in' }).click();
  await expect(page.locator(':focus')).toContainText('Screened in and assigned.');

  // The demo agency reviews supplements (the default): one written here waits to be submitted.
  const title = `Review e2e ${Date.now()}`;
  const write = page.getByRole('form', { name: 'Write supplement' });
  await write.getByRole('textbox', { name: /^Title/ }).fill(title);
  await write.getByRole('textbox', { name: /^Narrative/ }).fill('The witness called back with a plate.');
  await write.getByRole('button', { name: 'Write supplement' }).click();
  const supplement = page.getByRole('article', { name: new RegExp(title) });
  const review = supplement.getByRole('region', { name: /Supplement review/ });
  await expect(review).toContainText('Not submitted');
  await review.getByRole('button', { name: 'Submit supplement for review' }).click();
  await expect(page.locator(':focus')).toContainText('Supplement submitted for review.');
  await expect(review).toContainText(/Submitted .*Its text cannot change/);
  // While it waits, nobody changes it: no Edit.
  await expect(supplement.getByRole('button', { name: /Edit/ })).toHaveCount(0);

  // Another supervisor returns it with what to fix.
  const reviewer = await secondSupervisor(browser);
  const reviewerErrors = watchForErrors(reviewer);
  await reviewer.goto(`/app/cases/${caseId}`);
  const theirs = reviewer
    .getByRole('article', { name: new RegExp(title) })
    .getByRole('region', { name: /Supplement review/ });
  await theirs.getByRole('button', { name: 'Return supplement' }).click();
  const dialog = reviewer.getByRole('alertdialog', { name: 'Return this supplement?' });
  await expect(dialog.getByRole('textbox', { name: /What must be fixed/ })).toBeFocused();
  await dialog.getByRole('textbox', { name: /What must be fixed/ }).fill('Add when the witness called.');
  await dialog.getByRole('button', { name: 'Return' }).click();
  await expect(reviewer.locator(':focus')).toContainText('Supplement returned to its writer.');

  // Its writer sees what to fix, can change it again, and submits it again.
  await page.reload();
  await expect(review).toContainText('Add when the witness called.');
  await expect(supplement.getByRole('button', { name: /Edit/ })).toBeVisible();
  await review.getByRole('button', { name: 'Submit supplement for review' }).click();
  await expect(page.locator(':focus')).toContainText('Supplement submitted for review.');

  // The reviewer approves it; it is fixed from then on, and the history shows both rounds.
  await reviewer.reload();
  await theirs.getByRole('button', { name: 'Approve supplement' }).click();
  await reviewer
    .getByRole('alertdialog', { name: 'Approve this supplement?' })
    .getByRole('button', { name: 'Confirm approval' })
    .click();
  await expect(reviewer.locator(':focus')).toContainText('Supplement approved.');
  await expect(theirs).toContainText('A correction is a new supplement.');
  await theirs.getByText('Review history (2)').click();
  await expect(theirs.getByRole('table')).toContainText('Add when the witness called.');
  reviewerErrors();
  await reviewer.context().close();

  await page.reload();
  await expect(review).toContainText('Approved');
  await expect(supplement.getByRole('button', { name: /Edit/ })).toHaveCount(0);
  noErrors();
});

test('a filing: started from the arrest, filed with the certification, and accepted', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'filing', { arrest: true });
  await page.goto(`/app/cases/${caseId}`);
  await toolbar(page).getByRole('button', { name: 'Screen in' }).click();
  await choose(page, /Investigator/, /\(you/);
  await form(page, 'Screen in').getByRole('button', { name: 'Screen in' }).click();
  await expect(page.locator(':focus')).toContainText('Screened in and assigned.');

  const filing = page.getByRole('region', { name: 'Prosecutor filing' });
  await filing.getByRole('button', { name: 'Start a filing' }).click();
  const start = page.getByRole('form', { name: 'Start a filing' });
  // The likely defendant's arrest is chosen already (the classic form's start), shown in the arrest field.
  await expect(start.getByRole('button', { name: /Arrest \(optional\)/ })).toContainText(/ – .*Filer/);
  await expect(start.getByRole('button', { name: /Defendant/ })).toContainText('Filer');
  await choose(page, /Arrest \(optional\)/, 'None');
  await expect(start.getByRole('button', { name: /Arrest \(optional\)/ })).toContainText('None');
  await choose(page, /Arrest \(optional\)/, / – .*Filer/);
  await expect(start.getByRole('button', { name: /Arrest \(optional\)/ })).toContainText(/ – .*Filer/);
  await choose(page, /Custody now/, 'Released on bond');
  if (!(await start.getByRole('button', { name: /Prosecutor's office/ }).textContent())?.includes('County Attorney'))
    await choose(page, /Prosecutor's office/, 'County Attorney');
  const charges = start.getByRole('combobox', { name: 'Add a charge' });
  await charges.fill('assault');
  await page
    .getByRole('option', { name: /assault/i })
    .first()
    .click();
  await expect(start.getByRole('button', { name: /^Remove / })).toHaveCount(1);
  await start.getByRole('button', { name: 'Start filing' }).click();
  await expect(page.locator(':focus')).toContainText('Filing started as a draft.');

  await filing.getByRole('button', { name: 'File with prosecutor, filing 1' }).click();
  const file = page.getByRole('form', { name: 'File filing 1 with the prosecutor' });
  await choose(page, /Sent by/, 'Email');
  // Filing without the certification is refused on the form.
  await file.getByRole('button', { name: 'File with prosecutor' }).click();
  await expect(page.getByRole('alert').first()).toContainText('Certify the disclosure first.');
  await file.getByRole('checkbox', { name: /required to be disclosed/ }).focus();
  await page.keyboard.press('Space');
  await file.getByRole('button', { name: 'File with prosecutor' }).click();
  await expect(page.locator(':focus')).toContainText('disclosure 1');
  await expect(page.getByRole('region', { name: 'Case summary' })).toContainText('Pending: prosecution');

  await filing.getByRole('button', { name: 'Record decision, filing 1' }).click();
  await choose(page, /Decision/, 'Accepted');
  await page
    .getByRole('form', { name: 'Record the decision on filing 1' })
    .getByRole('button', { name: 'Record decision' })
    .click();
  await expect(page.locator(':focus')).toContainText('Decision recorded: Accepted.');
  await expect(filing).toContainText('Accepted');
  noErrors();
});

test('a supervisor closes a case as cleared by exceptional means, and reopened, the case says the incident is still cleared', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'exceptional clearance');
  await page.goto(`/app/cases/${caseId}`);

  // A supervisor who does not work the case and holds incident.clear closes it in one step (classic retirement B17).
  await toolbar(page).getByRole('button', { name: 'Close case' }).click();
  await choose(page, /Disposition/, 'Cleared by exceptional means');
  await choose(page, /Reason \(DE 4\)/, /^D = /);
  await expect(form(page, 'Close case').getByText('The offender is identified.')).toBeVisible();
  await form(page, 'Close case').getByText('All four conditions are met').click();
  await form(page, 'Close case')
    .getByRole('textbox', { name: /Explanation/ })
    .fill('The victim declined to cooperate in the prosecution.');
  await form(page, 'Close case').getByRole('button', { name: 'Close case' }).click();
  await expect(page.locator(':focus')).toContainText('Case closed.');
  await expect(page.getByRole('region', { name: 'Case summary' })).toContainText('Cleared by exceptional means');

  // Reopening leaves the incident's clearance in place: the case says so and where it is removed.
  await toolbar(page).getByRole('button', { name: 'Reopen' }).click();
  await form(page, 'Reopen')
    .getByRole('textbox', { name: /Reason/ })
    .fill('The victim now wants to prosecute.');
  await form(page, 'Reopen').getByRole('button', { name: 'Reopen case' }).click();
  await expect(page.locator(':focus')).toContainText('Case reopened.');
  const stillCleared = page.getByRole('region', { name: 'Incident still cleared' });
  await expect(stillCleared).toContainText('The incident is cleared exceptionally (D = ');
  await stillCleared.getByRole('link', { name: "incident's NIBRS section" }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}#sec-nibrs$/);
  await expect(page.getByText(/Exceptionally \(DE 4\): D = /)).toBeVisible();
  noErrors();
});
