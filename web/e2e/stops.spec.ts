import type { Browser, Locator, Page } from '@playwright/test';
import { expect, test } from './test';
import { focusInView, signInAsVisitor, watchForErrors } from './helpers';

// Field contacts and stop data (roadmap 1.17, PR 8a). The demo agency is in Texas, so its stops are asked the state's
// questions. Each test records its own contact or citation: the seeded ones (Modules.Records.UI/Demo/DemoFieldContacts.cs)
// stay as they are for the crawl and for a retry. (A file named field-* runs at the touch profiles only: playwright.config.ts.)

/** Answers a question of radio buttons (ChoiceField) by its words. */
async function answer(scope: Page | Locator, question: string, choice: string) {
  const group = scope.getByRole('radiogroup', { name: question });
  await group.getByText(choice, { exact: true }).click();
  await expect(group.getByRole('radio', { name: choice, exact: true })).toBeChecked();
}

/** Chooses a seeded location. A React Aria combobox opens its list on typing, not on a filled value. */
async function choosePlace(scope: Page | Locator, label: string) {
  const field = scope.getByRole('combobox', { name: label });
  await focusInView(field);
  await field.pressSequentially('14th');
  await field.page().getByRole('option', { name: /14th/ }).first().click();
}

/** A visitor with an account of their own beside the first one. */
async function anotherVisitor(browser: Browser) {
  const context = await browser.newContext();
  const page = await context.newPage();
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  return { page, noErrors, close: () => context.close() };
}

test('record a detention of somebody nobody identified, have it returned, correct it and have it reviewed', async ({
  page,
  browser,
}) => {
  test.slow();
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page
    .getByRole('navigation', { name: 'Primary' })
    .getByRole('link', { name: 'Field contacts', exact: true })
    .click();
  await expect(page.getByRole('heading', { level: 1, name: 'Field contacts' })).toBeVisible();
  await page.getByRole('link', { name: /New contact/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New field contact' })).toBeVisible();

  // Nothing said yet: the kind is asked for before anything is sent.
  await page.getByRole('button', { name: 'Save and submit' }).click();
  await expect(page.getByRole('alert').getByRole('link', { name: /^Kind of contact/ })).toBeVisible();

  await answer(page, 'Kind of contact', 'Detention');
  // The questions of a stop are asked of a stop only.
  await expect(page.getByRole('heading', { name: 'Stop data' })).toHaveCount(0);
  await page.getByRole('button', { name: /Reason \(required\)$/ }).click();
  await page.getByRole('option', { name: 'Suspicious person', exact: true }).click();
  await choosePlace(page, 'Location');
  await page.getByRole('textbox', { name: 'Where exactly' }).fill('Bus shelter, north side of the station');
  await page.getByRole('button', { name: 'Add a person not identified' }).click();
  const person = page.getByRole('group', { name: 'Person 1' });
  await person.getByRole('textbox', { name: 'Description at the time' }).fill('Adult, gray raincoat, black umbrella');
  await page
    .getByRole('textbox', { name: 'Legal basis' })
    .fill('Matched the description a caller gave minutes before.');
  await page.getByRole('button', { name: 'Save and submit' }).click();
  await expect(page.getByRole('heading', { level: 1, name: /^Field contact #\d+ / })).toBeVisible();
  await expect(page.getByText(/^Field contact #\d+ submitted\.$/)).toBeVisible();
  const status = page.getByRole('region', { name: 'Status' });
  await expect(status).toContainText('Awaiting review');
  const people = page.getByRole('region', { name: 'People' });
  await expect(people).toContainText('Unidentified');
  await expect(people).toContainText('gray raincoat');

  const reviewer = await anotherVisitor(browser);
  try {
    await reviewer.page.goto(page.url());
    await reviewer.page.getByRole('button', { name: 'Return to the officer…' }).click();
    const reason = reviewer.page.getByRole('alertdialog', { name: 'Return this field contact?' });
    await reason.getByRole('textbox').fill('Say how the detention ended.');
    await reason.getByRole('button', { name: /^Return/ }).click();
    await expect(reviewer.page.getByRole('region', { name: 'Status' })).toContainText('Draft');

    // The officer reads why, corrects it under the lock and submits it again.
    await page.reload();
    await expect(status).toContainText('Say how the detention ended.');
    await page.getByRole('button', { name: /^Modify/ }).click();
    await expect(page.getByText(/You are editing/)).toBeVisible();
    await page.getByRole('textbox', { name: 'Narrative' }).fill('Not the person called about. Released at the scene.');
    await page.getByRole('button', { name: /^Save/ }).first().click();
    await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
    await expect(page.getByText('Not the person called about. Released at the scene.')).toBeVisible();
    await page.getByRole('button', { name: /^Submit/ }).click();
    await expect(status).toContainText('Awaiting review');

    await reviewer.page.reload();
    await reviewer.page.getByRole('button', { name: 'Mark reviewed' }).click();
    await expect(reviewer.page.getByRole('region', { name: 'Status' })).toContainText('Reviewed');
    reviewer.noErrors();
  } finally {
    await reviewer.close();
  }
  noErrors();
});

test('record a stop from the citation written on it: nothing is typed twice, and what is missing is said', async ({
  page,
}) => {
  test.slow();
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`E2E stop ${Date.now()}`);
  await page.getByRole('combobox', { name: 'Defendant' }).focus();
  await page.keyboard.type('Reyes');
  await page.getByRole('option', { name: /Reyes/ }).first().click();
  await answer(page, 'From a motor vehicle stop?', 'Yes');
  await page.getByRole('button', { name: /^Create the citation/ }).click();
  await expect(page).toHaveURL(/\/app\/citations\/[0-9a-f-]{36}$/);
  const citation = page.url();
  const section = page.getByRole('region', { name: 'Motor vehicle stop' });
  await expect(section).toContainText('Stop data missing');

  // The list of citations whose stop data is missing names it, and stops naming it once the stop is recorded.
  const id = citation.split('/').pop() ?? '';
  const row = page.locator(`[role="row"][data-href$="${id}"]`);
  await page.goto('/app/citations');
  const filters = page.getByRole('search', { name: 'Filter citations' });
  await filters.getByText('Stop data missing', { exact: true }).click();
  await filters.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page).toHaveURL(/stopDataMissing=true/);
  await expect(row).toContainText('Stop data missing');

  await page.goto(citation);
  await section.getByRole('button', { name: 'Record stop data' }).click();
  const form = section.getByRole('form', { name: 'Record the stop' });
  await expect(form).toContainText('Code of Criminal Procedure');
  // The race of the driver is the officer's to say: the citation's is not filled in.
  const race = form.getByRole('radiogroup', { name: 'Driver’s race or ethnicity' });
  await expect(race.getByRole('radio', { checked: true })).toHaveCount(0);

  await answer(form, 'Reason for the stop', 'Moving traffic violation');
  await answer(form, 'Kind of road or place', 'City street');
  await answer(form, 'Was the driver’s race or ethnicity known before the stop?', 'No');
  await answer(form, 'Driver’s race or ethnicity', 'White');
  await answer(form, 'How the race or ethnicity is known', 'Stated by the driver');
  await answer(form, 'Driver’s gender', 'Male');
  await answer(form, 'Was a search made?', 'No');
  await answer(form, 'Result of the stop', 'Citation');
  // The citation has no place and no vehicle: both are asked here, and the last question is left open on purpose.
  await choosePlace(form, 'Place of the stop');
  await expect(form.getByRole('status')).toContainText('1 answer is still open');
  await form.getByRole('button', { name: 'Record the stop' }).click();
  await expect(form.getByRole('alert')).toContainText('Give the plate, choose the vehicle or describe it.');
  await form.getByRole('textbox', { name: 'Plate', exact: true }).fill('e2e 4417');
  await form.getByRole('button', { name: 'Record the stop' }).click();
  await expect(section).toContainText(/Field contact #\d+ is recorded as a draft/);

  // The stop's own page says what is needed; its questions are finished under the lock and it is submitted.
  await section.getByRole('link', { name: /^Motor vehicle stop #\d+$/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: /^Field contact #\d+ / })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Status' })).toContainText('Needed before it is submitted');
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await answer(page, 'Was physical force that resulted in bodily injury used?', 'No');
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await page.getByRole('button', { name: /^Submit/ }).click();
  await expect(page.getByRole('region', { name: 'Status' })).toContainText('Submitted');
  await expect(page.getByRole('region', { name: 'Stop data' })).toContainText('Moving traffic violation');

  await page
    .getByRole('region', { name: 'Linked reports' })
    .getByRole('link', { name: /^Citation/ })
    .click();
  await expect(section.getByRole('link', { name: /^Motor vehicle stop #\d+$/ })).toBeVisible();
  await expect(section).not.toContainText('Stop data missing');
  await expect(section.getByRole('button', { name: 'Record stop data' })).toHaveCount(0);
  noErrors();
});

test('the list keeps its filters in the address, and a contact opens by its number', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/field-contacts');
  const filters = page.getByRole('search', { name: 'Filter field contacts' });
  await filters.getByRole('button', { name: /Kind$/ }).click();
  await page.getByRole('option', { name: 'Detention', exact: true }).click();
  await filters.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page).toHaveURL(/kind=Detention/);
  const rows = page.locator('[role="row"][data-href]');
  // The seeded detention of two people: one line, one person (D9).
  const seeded = rows
    .filter({ hasText: 'Reyes, Anthony Michael' })
    .filter({ hasText: 'Follow-up to a call for service' });
  await expect(seeded.first()).toBeVisible();
  await expect(seeded.first()).not.toContainText('Companion');
  const number = /\d+/.exec(await seeded.first().innerText())?.[0] ?? '';

  await page.goto(`/app/field-contacts/by-number/${number}`);
  await expect(page.getByRole('heading', { level: 1, name: `Field contact #${number}` })).toBeVisible();
  await expect(page).toHaveURL(/\/app\/field-contacts\/[0-9a-f-]{36}$/);
  await expect(page.getByRole('region', { name: 'People' }).getByRole('group')).toHaveCount(2);

  // The search box finds it by its number (1.17 PR 9), and says of it neither the people nor the place.
  await page.goto('/app/search');
  const box = page.getByRole('searchbox', { name: 'Search for' });
  await box.fill(number);
  await box.press('Enter');
  const found = page.getByRole('region', { name: 'Field contacts, 1', exact: true });
  await expect(found.getByRole('listitem')).toContainText('Detention');
  await expect(found.getByRole('listitem')).not.toContainText('Reyes');
  await found.getByRole('link', { name: `#${number}` }).click();
  await expect(page.getByRole('heading', { level: 1, name: `Field contact #${number}` })).toBeVisible();
  noErrors();
});

test('find a contact by a person, a plate or a place, and from the person’s own profile', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/field-contacts');
  await page.getByRole('link', { name: 'Find', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Find a field contact' })).toBeVisible();
  const form = page.getByRole('search', { name: 'Find a field contact' });
  await form.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page.getByText(/Enter a person, a plate or a place/)).toBeVisible();

  // The seeded encounter with Priya Patel: typed as an officer would, found by her, and nowhere in the address.
  await form.getByRole('textbox', { name: 'Person' }).fill('patel, priya');
  await form.getByRole('button', { name: 'Search', exact: true }).click();
  const row = page.locator('[role="row"][data-href]').filter({ hasText: '1501 Quillwood St' }).first();
  await expect(row).toContainText('Patel');
  expect(page.url()).toMatch(/\/app\/field-contacts\/search$/);
  const number = /\d+/.exec(await row.innerText())?.[0] ?? '';
  await row.click();
  await expect(page.getByRole('heading', { level: 1, name: `Field contact #${number}` })).toBeVisible();

  // Her profile has the contact, with her part in it, and leads back to it.
  await page.getByRole('region', { name: 'People' }).getByRole('link', { name: /Patel/ }).click();
  const contacts = page.getByRole('region', { name: /^Field contacts/ });
  await expect(contacts.getByRole('listitem').filter({ hasText: `#${number}` })).toContainText('Person contacted');
  await contacts.getByRole('link', { name: `Field contact ${number}` }).click();
  await expect(page.getByRole('heading', { level: 1, name: `Field contact #${number}` })).toBeVisible();

  // Back to the search: its words and what it found are still there.
  await page.goBack();
  await page.goBack();
  await page.goBack();
  await expect(form.getByRole('textbox', { name: 'Person' })).toHaveValue('patel, priya');
  await expect(row).toBeVisible();
  noErrors();
});

test('keep a contact on hold and release it, and propose an expired one for disposal', async ({ page }) => {
  test.slow();
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The seeded contact of more than three years ago, on hold for the records clerk: said with its reason on its tab.
  await page.goto('/app/field-contacts/retention?tab=held');
  const held = page.locator('[role="row"][data-href]').first();
  await expect(held).toBeVisible();

  // A hold on a contact of this test's own.
  await page.goto('/app/field-contacts/new');
  await answer(page, 'Kind of contact', 'Observation');
  await page.getByRole('button', { name: /Reason \(required\)$/ }).click();
  await page.getByRole('option', { name: 'Suspicious person', exact: true }).click();
  await choosePlace(page, 'Location');
  await page.getByRole('button', { name: 'Add a person not identified' }).click();
  await page
    .getByRole('group', { name: 'Person 1' })
    .getByRole('textbox', { name: 'Description at the time' })
    .fill('Adult, red cap');
  await page.getByRole('button', { name: 'Save and submit' }).click();
  const retention = page.getByRole('region', { name: 'Retention' });
  await expect(retention).toContainText('Kept until');
  await retention.getByRole('button', { name: 'Place a hold…' }).click();
  const place = page.getByRole('dialog', { name: 'Place a hold' });
  await place.getByRole('textbox', { name: 'Why it is held' }).fill('A civil claim names the shelter.');
  const review = new Date(Date.now() + 60 * 24 * 3600 * 1000).toISOString().slice(0, 10);
  await place.getByLabel('Decide again by').fill(review);
  await place.getByRole('button', { name: 'Place the hold' }).click();
  await expect(retention).toContainText('On hold until');
  await expect(retention).toContainText('A civil claim names the shelter.');
  await retention.getByRole('button', { name: /^Release the hold/ }).click();
  const release = page.getByRole('alertdialog', { name: 'Release this hold?' });
  await release.getByRole('textbox').fill('The claim was withdrawn.');
  await release.getByRole('button', { name: 'Release' }).click();
  await expect(retention).toContainText('1 released hold');

  // The seeded expired contact. A proposal left by an earlier try is withdrawn first, as this one is at the end.
  const withdraw = async () => {
    const button = page.getByRole('button', { name: 'Withdraw…' }).first();
    await button.click();
    await page.getByRole('button', { name: 'Withdraw the proposal' }).click();
    await expect(page.getByText(/The proposal is withdrawn/)).toBeVisible();
  };
  await page.goto('/app/field-contacts/retention');
  await expect(page.locator('[role="row"][data-href]').first()).toBeVisible();
  const all = page.getByRole('button', { name: 'Choose all on this page' });
  if (!(await all.isVisible())) {
    await page.getByRole('tab', { name: 'Proposed for disposal' }).click();
    await withdraw();
    await page.getByRole('tab', { name: 'Past their period' }).click();
  }
  await all.click();
  await page.getByRole('button', { name: /^Propose disposal of 1/ }).click();
  const propose = page.getByRole('dialog', { name: /^Propose disposal of 1/ });
  await propose.getByRole('textbox', { name: /schedule item/ }).fill('PS4125-05b');
  await propose.getByRole('textbox', { name: /^Reason/ }).fill('The period is over and nothing keeps it.');
  await propose.getByRole('button', { name: 'Propose disposal', exact: true }).click();
  await expect(page.getByText(/1 field contact proposed for disposal/)).toBeVisible();
  await expect(page.getByRole('list', { name: 'Proposals' })).toContainText('schedule item PS4125-05b');
  await withdraw();
  noErrors();
});
