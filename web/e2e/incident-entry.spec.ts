// A report entered by type (roadmap 4.13, entry by type, E7 to E11 and E19 to E22): "What happened?", the type's own
// page, and the one save. Driven by role and name, by the keyboard alone, and again on a phone's width.
import type { Locator, Page } from '@playwright/test';
import { expect, test } from './test';
import {
  antiforgery,
  chooseFirst,
  fillDateTime,
  focusInView,
  signInAsVisitor,
  standsStill,
  watchForErrors,
} from './helpers';
import { keepsLayoutRules } from './interfaceHelpers';

/** The saves the page sent, with each answer's status: a second press must not send a second one. */
function watchSaves(page: Page) {
  const saves: number[] = [];
  page.on('response', (r) => {
    if (r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/v1/incidents/start')
      saves.push(r.status());
  });
  return saves;
}

/** Another minute of the year before in every run: the same place at the same time is asked about, as it should be. */
const aMinute = (later = 0) =>
  new Date(Date.UTC(2025, 0, 1) + ((Date.now() % 500_000) + later) * 60_000).toISOString().slice(0, 16);

/** A serial number of the test's own. */
const aSerial = () => `E2E${Date.now().toString(36).toUpperCase()}`;

const stateReport = (page: Page) => page.getByRole('region', { name: 'For the state report' });
const taken = (page: Page) => page.getByRole('region', { name: 'What was taken' });

/** What the report holds for the state, over the API. */
async function nibrsOf(page: Page) {
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';
  const answer = await page.request.get(`/api/v1/incidents/${id}/nibrs`);
  expect(answer.status()).toBe(200);
  return (await answer.json()) as {
    offenses: { offenseCode: string; details: { attemptedCompleted: string | null; biasMotivations: string[] } }[];
    victims: { details: { offenseCodes: string[] } }[];
    offenders: { isUnknown: boolean }[];
    property: { segments: { lossType: string }[] | null } | null;
  };
}

// A touch screen beside the keyboard and the mouse: the layout rules are measured at touch sizes.
test.use({ hasTouch: true });

test('an information report entered by keyboard alone is saved once when Save is pressed twice', async ({ page }) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  // Reached from inside the app, as an officer does: the heading must not take the focus back from the box.
  await page.goto('/app/incidents');
  await page.getByRole('link', { name: 'New incident' }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/start$/);

  // The box has the focus: typing narrows the list and Enter starts the first type left.
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('information');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Other information report/ })).toBeVisible();

  const description = `A wallet handed in at the front desk, ${Date.now()}`;
  await page.getByRole('textbox', { name: 'Description' }).focus();
  await page.keyboard.type(description);

  // A person who is not on file, typed on the page: nothing of them is saved until the report is.
  await page.getByRole('button', { name: 'Add a person who is not on file' }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('textbox', { name: 'Last name' })).toBeFocused();
  await page.keyboard.type(`Entrytest${Date.now()}`);
  await page.keyboard.press('Tab');
  await page.keyboard.type('Morgan');
  await page.keyboard.press('Enter');
  // The focus is on their role: the list opens, typing finds the role and Enter takes it.
  await expect(page.getByRole('button', { name: /Role of Entrytest/ })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('listbox')).toBeVisible();
  await page.keyboard.type('Witness');
  await expect(page.getByRole('option', { name: 'Witness' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('list', { name: /^Roles of Entrytest/ })).toContainText('Witness');

  await page.getByRole('textbox', { name: 'What you saw and did' }).focus();
  await page.keyboard.type('I took the wallet in and spoke to the person who found it.');

  // Two presses, one save, and nothing goes in while it runs: what was typed then would be on no report.
  let letGo = () => {};
  const held = new Promise<void>((resolve) => (letGo = resolve));
  await page.route('**/api/v1/incidents/start', async (route) => {
    await held;
    await route.continue();
  });
  await page.keyboard.press('Alt+s');
  await page.keyboard.press('Alt+s');
  await expect(page.getByRole('button', { name: 'Saving…' })).toBeVisible();
  await page.keyboard.type(' Too late.');
  await expect(page.locator('textarea').last()).toHaveValue(/spoke to the person who found it\.$/);
  letGo();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.getByRole('heading', { level: 1, name: /^Incident / })).toBeVisible();
  await expect(page.getByText(description).first()).toBeVisible();
  await expect(page.getByText(/Entrytest\d+, Morgan/).first()).toBeVisible();
  expect(saves).toEqual([201]);
  noErrors();
});

test('a new person who is on file already is asked about, and the record on file is used', async ({ page }) => {
  const noErrors = watchForErrors(page, [409]);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  // Letters only: the match leaves digits out of a name, so two runs' people would be one.
  const last = `Onfile${[...String(Date.now())].map((d) => 'abcdefghij'[Number(d)]).join('')}`;
  const created = await page.request.post('/api/v1/names', {
    headers: await antiforgery(page),
    data: { nameType: 'Person', lastOrBusinessName: last, firstName: 'Dana', dateOfBirth: '1988-03-14' },
  });
  expect(created.status(), await created.text()).toBe(201);
  const { name } = (await created.json()) as { name: { recordNumber: number } };

  await page.goto('/app/incidents/start');
  await page.getByRole('link', { name: /Other information report/ }).click();
  await page.getByRole('textbox', { name: 'Description' }).fill(`Dana again, ${Date.now()}`);
  await page.getByRole('button', { name: 'Add a person who is not on file' }).click();
  await page.getByRole('textbox', { name: 'Last name' }).fill(last);
  await page.getByRole('textbox', { name: 'First name' }).fill('Dana');
  await page.getByLabel('Date of birth').fill('1988-03-14');
  await page.getByRole('button', { name: 'Add to the report' }).click();
  await page.getByRole('button', { name: `Role of ${last}, Dana` }).click();
  await page.getByRole('option', { name: 'Witness' }).click();
  await page.getByRole('button', { name: /^Save as draft/ }).click();

  const asked = page.getByRole('region', { name: 'Before this is saved: 1 question' });
  await expect(asked.getByRole('heading', { name: /^Before this is saved/ })).toBeFocused();
  await keepsLayoutRules(page, 'the questions of a save');
  await asked
    .getByRole('button', { name: new RegExp(`^Use this one for ${last}, Dana: No\\. ${name.recordNumber}$`) })
    .click();
  await asked.getByRole('button', { name: 'Save as draft with these answers' }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.getByText(`${last}, Dana`).first()).toBeVisible();
  // Asked once, saved once, and the record on file is the one on the report.
  expect(saves).toEqual([409, 201]);
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';
  const people = await (await page.request.get(`/api/v1/incidents/${id}/persons`)).text();
  expect(people).toContain(`"nameRecordNumber":${name.recordNumber}`);
  noErrors();
});

test('a report sent on without what the agency requires is saved, and its draft says what to add', async ({ page }) => {
  // The submit is refused (422) after the save: no time and no place were given.
  const noErrors = watchForErrors(page, [422]);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await page.getByRole('link', { name: /Other information report/ }).click();
  await page.getByRole('textbox', { name: 'Description' }).fill(`Left without a place, ${Date.now()}`);
  await page.getByRole('textbox', { name: 'What you saw and did' }).fill('I wrote down what the caller told me.');
  await page.getByRole('button', { name: 'Save and submit' }).dblclick();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  // Opened for editing, as a draft is after Create. The list names the step from there, so it is looked for only then: until
  // the lock arrives it says "Before you submit this report for review, add:".
  await expect(page.getByText('You are editing')).toBeVisible();
  const lacks = page.getByRole('region', {
    name: 'Before you save and release this report, then submit it for review, add:',
  });
  await expect(lacks.getByRole('link', { name: 'a location' })).toBeVisible();
  expect(saves).toEqual([201]);
  noErrors();
});

test('a save whose answer is lost is never told as not saved, and the same press again finds the one report', async ({
  page,
}) => {
  const noErrors = watchForErrors(page, [], { cutsConnection: true });
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await page.getByRole('link', { name: /Other information report/ }).click();
  await page.getByRole('textbox', { name: 'Description' }).fill(`The connection went, ${Date.now()}`);

  // The server saves it, and its answer never arrives. The officer asked to leave meanwhile.
  let letGo = () => {};
  const held = new Promise<void>((resolve) => (letGo = resolve));
  let first: { recordNumber: number } | undefined;
  await page.route('**/api/v1/incidents/start', async (route) => {
    const answer = await route.fetch();
    first = (await answer.json()) as { recordNumber: number };
    await held;
    await route.abort('internetdisconnected');
  });
  await page.getByRole('button', { name: /^Save as draft/ }).click();
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Incidents' }).click();
  const leave = page.getByRole('alertdialog', { name: 'Leave this page?' });
  await expect(leave).toContainText('The report is being saved now.');
  letGo();
  // How it ended takes the place of that question, and has the focus.
  await expect(leave).toBeHidden();
  const said = page.getByText('The report may have been saved');
  await expect(page.locator(':focus').filter({ has: said })).toBeVisible();
  await page.unroute('**/api/v1/incidents/start');

  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Incidents' }).click();
  await expect(leave).toContainText('look for it among the incidents before you start it again');
  await leave.getByRole('button', { name: 'Cancel' }).click();
  await page.getByRole('button', { name: /^Save as draft/ }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  // 200, not 201: the report the first press saved.
  expect(saves).toEqual([200]);
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';
  const report = (await (await page.request.get(`/api/v1/incidents/${id}`)).json()) as { recordNumber: number };
  expect(report.recordNumber).toBe(first?.recordNumber);
  noErrors();
});

test('a vehicle burglary entered by keyboard alone fills in the state report, and is saved once when pressed twice', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('vehicle burglary');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Vehicle burglary/ })).toBeVisible();

  // The two occurred times, under the page's own words.
  await fillDateTime(page, 'Last seen fine', aMinute());
  await fillDateTime(page, 'Found', aMinute(90));

  // The owner reported it: one press for both roles.
  const last = `Ownertest${[...String(Date.now())].map((d) => 'abcdefghij'[Number(d)]).join('')}`;
  await page.getByRole('button', { name: 'Add a person who is not on file' }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('textbox', { name: /^Last name/ })).toBeFocused();
  await page.keyboard.type(last);
  await page.keyboard.press('Tab');
  await page.keyboard.type('Ana');
  await page.keyboard.press('Enter');
  await page.getByRole('button', { name: /^Victim, and reported it/ }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('list', { name: `Roles of ${last}, Ana` }).getByRole('listitem')).toHaveCount(2);

  await page
    .getByRole('radiogroup', { name: 'Do we know who did it?' })
    .getByRole('radio', { name: 'Nobody saw anyone' })
    .focus();
  await page.keyboard.press('Space');

  // An item is a few keys, and Enter adds it: the page's own Enter, which saves, is not reached.
  await page
    .getByRole('radiogroup', { name: 'Was anything taken?' })
    .getByRole('radio', { name: 'Yes', exact: true })
    .focus();
  await page.keyboard.press('Space');
  const serial = aSerial();
  await taken(page)
    .getByRole('button', { name: /Kind of item/ })
    .focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('listbox')).toBeVisible();
  await page.keyboard.type('Computer');
  await page.keyboard.press('Enter');
  await taken(page).getByRole('textbox', { name: 'Make' }).focus();
  await page.keyboard.type('Dell');
  await page.keyboard.press('Tab');
  await page.keyboard.type('Latitude');
  await taken(page).getByRole('textbox', { name: 'Value, in dollars' }).focus();
  await page.keyboard.type('900');
  await page.keyboard.press('Tab');
  await page.keyboard.type(serial);
  await page.keyboard.press('Enter');
  await expect(taken(page).getByRole('list', { name: 'What was taken' })).toContainText(serial);
  await expect(taken(page).getByRole('button', { name: 'Another item' })).toBeFocused();
  expect(saves).toEqual([]);

  // Filled in from what was entered, and said so; the bias question is asked and holds nothing chosen.
  await expect(stateReport(page)).toContainText('(23F)');
  await expect(stateReport(page)).toContainText('Unknown: nobody saw anyone (00)');
  const bias = stateReport(page).getByRole('radiogroup', { name: /chosen out of bias/ });
  await expect(bias.getByRole('radio', { checked: true })).toHaveCount(0);
  await bias.getByRole('radio', { name: 'No', exact: true }).focus();
  await page.keyboard.press('Space');

  const narrative = page.getByRole('textbox', { name: 'What you saw and did' });
  await expect(narrative).toHaveValue('No suspect was seen.');
  await narrative.focus();
  await page.keyboard.press('End');
  await page.keyboard.type(' The rear window was broken. I found no cameras.');
  await keepsLayoutRules(page, 'the vehicle burglary page');

  await page.keyboard.press('Alt+s');
  await page.keyboard.press('Alt+s');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.getByText(`${last}, Ana`).first()).toBeVisible();
  expect(saves).toEqual([201]);
  const state = await nibrsOf(page);
  expect(state.offenses).toMatchObject([
    { offenseCode: '23F', details: { attemptedCompleted: 'C', biasMotivations: ['88'] } },
  ]);
  expect(state.victims).toMatchObject([{ details: { offenseCodes: ['23F'] } }]);
  expect(state.offenders).toMatchObject([{ isUnknown: true }]);
  noErrors();
});

test('a shoplifting entered by keyboard alone, with the shop as its victim, files the theft and says when it is a robbery', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('theft');
  await page.getByRole('link', { name: /Theft/ }).first().focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Theft/ })).toBeVisible();
  const happened = aMinute();
  await fillDateTime(page, 'When it happened, or last seen', happened);

  const press = async (question: string | RegExp, option: string | RegExp) => {
    await page
      .getByRole('radiogroup', { name: question })
      .getByRole('radio', { name: option, exact: typeof option === 'string' })
      .focus();
    await page.keyboard.press('Space');
  };
  await press('What kind of theft?', /shop/i);
  await expect(stateReport(page)).toContainText('(23C)');
  // With force it is a robbery: no offense is filled in and nothing entered is lost.
  await press(/^Was any force or threat used/, 'Yes');
  await expect(
    page.getByText(/^With force or a threat this is a robbery for the state report\./).first(),
  ).toBeVisible();
  await expect(stateReport(page)).not.toContainText('(23C)');
  await press(/^Was any force or threat used/, 'No');
  await expect(stateReport(page)).toContainText('(23C)');

  // The shop, which is not on file: nothing of it is saved until the report is.
  const shop = `Shoptest${[...String(Date.now())].map((d) => 'abcdefghij'[Number(d)]).join('')}`;
  await page.getByRole('button', { name: 'Add a business' }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('textbox', { name: 'Name of the business' })).toBeFocused();
  await page.keyboard.type(shop);
  await page.keyboard.press('Enter');
  await page.getByRole('button', { name: /^Victim(?!, and)/ }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('list', { name: `Roles of ${shop}` })).toContainText('Victim');

  await press('Do we know who did it?', 'Nobody saw anyone');
  await press('Did they get away with anything?', 'Yes');
  await taken(page)
    .getByRole('button', { name: /Kind of item/ })
    .focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('listbox')).toBeVisible();
  await page.keyboard.type('Clothes');
  await page.keyboard.press('Enter');
  await taken(page).getByRole('textbox', { name: 'Value, in dollars' }).focus();
  await page.keyboard.type('120');
  // Got back at the door: on the report as stolen and as recovered, with the date the state report wants.
  await taken(page).getByRole('checkbox', { name: 'It has been recovered' }).focus();
  await page.keyboard.press('Space');
  await taken(page).getByLabel('Date recovered').fill(happened.slice(0, 10));
  await page.keyboard.press('Enter');
  await expect(taken(page).getByRole('button', { name: 'Another item' })).toBeFocused();

  // Asked and never filled in: what kind of victim a business is, and bias.
  const kindOfVictim = stateReport(page).getByRole('radiogroup', { name: `What kind of victim is ${shop}?` });
  await expect(kindOfVictim.getByRole('radio', { checked: true })).toHaveCount(0);
  await kindOfVictim.getByRole('radio', { name: /^Business/ }).focus();
  await page.keyboard.press('Space');
  await press(/chosen out of bias/, 'No');
  await keepsLayoutRules(page, 'the theft page');

  await page.getByRole('textbox', { name: 'What you saw and did' }).focus();
  await page.keyboard.press('Control+End');
  await page.keyboard.type(' The clerk showed me the empty rack.');
  await page.keyboard.press('Alt+s');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.getByText(shop).first()).toBeVisible();
  expect(saves).toEqual([201]);
  const state = await nibrsOf(page);
  expect(state.offenses).toMatchObject([
    { offenseCode: '23C', details: { attemptedCompleted: 'C', biasMotivations: ['88'] } },
  ]);
  expect(state.victims).toMatchObject([{ details: { offenseCodes: ['23C'], victimType: 'B' } }]);
  expect(state.property?.segments?.map((segment) => segment.lossType).sort()).toEqual(['5', '7']);
  expect(state.offenders).toMatchObject([{ isUnknown: true }]);
  noErrors();
});

test('a burglary entered by keyboard alone files how they got in, with a truck taken from the garage as an item', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('burglary');
  await page.getByRole('link', { name: /^Burglary/ }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Burglary/ })).toBeVisible();
  await fillDateTime(page, 'Last seen fine', aMinute(2));

  const press = async (question: string | RegExp, option: string | RegExp) => {
    await page
      .getByRole('radiogroup', { name: question })
      .getByRole('radio', { name: option, exact: typeof option === 'string' })
      .focus();
    await page.keyboard.press('Space');
  };
  await press('Did they get in?', 'Yes');
  await press('How did they get in?', /^By force/);
  await expect(stateReport(page)).toContainText('Force (F)');
  await press('Kind of place', /^Home/);
  await press('Do we know who did it?', 'Nobody saw anyone');
  await press('Was anything taken?', 'Yes');
  await taken(page)
    .getByRole('button', { name: /Kind of item/ })
    .focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('listbox')).toBeVisible();
  await page.keyboard.type('Trucks');
  await page.keyboard.press('Enter');
  await taken(page).getByRole('textbox', { name: 'Value, in dollars' }).focus();
  await page.keyboard.type('9000');
  await page.keyboard.press('Enter');
  await expect(taken(page).getByRole('button', { name: 'Another item' })).toBeFocused();
  await press(/chosen out of bias/, 'No');
  await keepsLayoutRules(page, 'the burglary page');

  await page.getByRole('textbox', { name: 'What you saw and did' }).focus();
  await page.keyboard.press('Control+End');
  await page.keyboard.type(' The side door of the garage was split at the lock.');
  await page.keyboard.press('Alt+s');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  expect(saves).toEqual([201]);
  const state = await nibrsOf(page);
  expect(state.offenses).toMatchObject([
    { offenseCode: '220', details: { attemptedCompleted: 'C', methodOfEntry: 'F', biasMotivations: ['88'] } },
  ]);
  expect(state.property?.segments?.map((segment) => segment.lossType)).toEqual(['7']);
  noErrors();
});

test('drugs and a handgun entered by keyboard alone file each its own offense against society, and lead on to the arrest', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('drugs');
  await page.getByRole('link', { name: /^Drugs or weapon found/ }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Drugs or weapon found/ })).toBeVisible();

  const found = page.getByRole('region', { name: 'What was found' });
  const pressButton = async (name: string) => {
    await found.getByRole('button', { name, exact: true }).focus();
    await page.keyboard.press('Enter');
  };
  /** The list that has the focus, opened, with the option that starts so. */
  const pick = async (name: RegExp, typed: string) => {
    await found.getByRole('button', { name }).focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('listbox')).toBeVisible();
    await page.keyboard.type(typed);
    await page.keyboard.press('Enter');
    await expect(page.getByRole('listbox')).toHaveCount(0);
  };
  await pressButton('Add a drug');
  await expect(found.getByRole('button', { name: /Which drug/ })).toBeFocused();
  await pick(/Which drug/, 'Marijuana');
  await found.getByRole('textbox', { name: 'Amount' }).focus();
  await page.keyboard.type('2.5');
  await pick(/Measured in/, 'Gram');
  await pressButton('Add this drug');
  await expect(found.getByRole('button', { name: 'Another drug' })).toBeFocused();
  await pressButton('Add a weapon');
  await pick(/What kind of weapon/, 'Handgun');
  await found.getByRole('textbox', { name: 'Make' }).focus();
  await page.keyboard.type('Glock');
  // Enter in a field adds the weapon, and does not save the page.
  await page.keyboard.press('Enter');
  await expect(found.getByRole('listitem')).toHaveCount(2);
  for (const thing of ['drugs', 'weapon']) {
    await found
      .getByRole('group', { name: `What were they doing with the ${thing}?` })
      .getByRole('checkbox', { name: 'Had it, or hid it' })
      .focus();
    await page.keyboard.press('Space');
  }
  await expect(stateReport(page)).toContainText('(35A)');
  await expect(stateReport(page)).toContainText('(520)');
  await expect(stateReport(page)).toContainText('Society');

  await fillDateTime(page, 'When it was found', aMinute(2));
  const press = async (question: string | RegExp, option: string | RegExp) => {
    await page
      .getByRole('radiogroup', { name: question })
      .getByRole('radio', { name: option, exact: typeof option === 'string' })
      .focus();
    await page.keyboard.press('Space');
  };
  await press('Do we know who had it?', 'Nobody was there, and nobody was seen');
  await press('Kind of place', /^Parking lot/);
  await press(/done out of bias/, 'No');
  await keepsLayoutRules(page, 'the page of drugs or a weapon');

  await page.keyboard.press('Alt+s');
  // Nobody to arrest, and the evidence is the next thing.
  await expect(page.getByRole('link', { name: 'Take the evidence in' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Add the arrest' })).toHaveCount(0);
  expect(saves).toEqual([201]);
  await page.getByRole('link', { name: 'Take the evidence in' }).press('Enter');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.locator('#sec-property')).toBeInViewport();
  const state = await nibrsOf(page);
  expect(state.offenses.map((o) => o.offenseCode).sort()).toEqual(['35A', '520']);
  expect(state.offenses).toMatchObject([
    { details: { attemptedCompleted: 'C', biasMotivations: ['88'] } },
    { details: { attemptedCompleted: 'C', biasMotivations: ['88'] } },
  ]);
  expect(state.victims.map((v) => v.details.offenseCodes.sort())).toEqual([['35A', '520']]);
  // The drugs are seized property of the state report; the handgun, evidence, is none.
  expect(state.property?.segments?.map((segment) => segment.lossType)).toEqual(['6']);
  noErrors();
});

test('found property entered by keyboard alone is saved in the role Found, with no offense, and leads on to taking it in', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('found property');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Found property/ })).toBeVisible();
  await expect(stateReport(page)).toHaveCount(0);

  const found = page.getByRole('region', { name: 'What was found' });
  await found.getByRole('button', { name: /Kind of item/ }).focus();
  // The field stands open from the start, and its list does not open until it has been read.
  await expect(async () => {
    await page.keyboard.press('Enter');
    await expect(page.getByRole('listbox')).toBeVisible({ timeout: 1000 });
  }).toPass();
  await page.keyboard.type('Purses');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('listbox')).toHaveCount(0);
  await found.getByRole('textbox', { name: 'Color' }).focus();
  await page.keyboard.type('brown');
  await page.keyboard.press('Enter');
  await expect(found.getByRole('listitem')).toHaveCount(1);
  await fillDateTime(page, 'When it was found', aMinute(4));
  await keepsLayoutRules(page, 'the page of found property');

  await page.keyboard.press('Alt+s');
  await expect(page.getByRole('link', { name: 'Take it in' })).toBeVisible();
  expect(saves).toEqual([201]);
  await page.getByRole('link', { name: 'Take it in' }).press('Enter');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  await expect(page.locator('#sec-property')).toBeInViewport();
  await expect(page.getByRole('region', { name: 'Property' })).toContainText('Found');
  const state = await nibrsOf(page);
  expect([state.offenses, state.victims, state.property?.segments ?? []]).toEqual([[], [], []]);
  noErrors();
});

test('a welfare check says who was checked on and who asked, and starts the narrative with them', async ({ page }) => {
  const noErrors = watchForErrors(page);
  const last = `Checktest${[...String(Date.now())].map((d) => 'abcdefghij'[Number(d)]).join('')}`;
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await page.getByRole('link', { name: /^Welfare check/ }).click();
  for (const [first, role] of [
    ['Joe', 'Checked on'],
    ['Ana', 'Asked for the check'],
  ] as const) {
    await page.getByRole('button', { name: 'Add a person who is not on file' }).click();
    await page.getByRole('textbox', { name: /^Last name/ }).fill(last);
    await page.getByRole('textbox', { name: 'First name' }).fill(first);
    await page.getByRole('button', { name: 'Add to the report' }).click();
    await page.getByRole('button', { name: new RegExp(`^${role} ?: ${last}, ${first}`) }).click();
  }
  await fillDateTime(page, 'Last heard from', aMinute(5));
  await chooseFirst(page, 'Location', 'Ave');
  await expect(page.getByRole('textbox', { name: 'What you saw and did' })).toHaveValue(
    new RegExp(`^Ana ${last} asked for a check on Joe ${last} at `),
  );
  await keepsLayoutRules(page, 'the page of a welfare check');
  await page.getByRole('button', { name: /^Save as draft/ }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  expect((await nibrsOf(page)).offenses).toEqual([]);
  noErrors();
});

test('a stolen vehicle entered by keyboard alone is typed once, and is the item that names it on the report', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('stolen');
  await page.getByRole('link', { name: /^Stolen vehicle/ }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Stolen vehicle/ })).toBeVisible();

  // Its plate is looked up first; one that is not on file goes into the new vehicle, so it is typed once.
  const plate = `E${Date.now().toString(36).toUpperCase().slice(-6)}`;
  const vehicle = page.getByRole('region', { name: 'The vehicle' });
  await vehicle.getByRole('combobox', { name: 'Vehicle in the index' }).focus();
  await page.keyboard.type(plate);
  await expect(page.getByText('No vehicle found. Try another way to find it.')).toBeVisible();
  await page.keyboard.press('Tab');
  await vehicle.getByRole('button', { name: 'Enter it as a new vehicle' }).focus();
  await page.keyboard.press('Enter');
  await expect(vehicle.getByRole('textbox', { name: 'License plate' })).toBeFocused();
  await expect(vehicle.getByRole('textbox', { name: 'License plate' })).toHaveValue(plate);
  // Opened by the keyboard and answered by typing the first letters.
  const pick = async (field: RegExp, typed: string) => {
    await vehicle.getByRole('button', { name: field }).focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('listbox')).toBeVisible();
    await page.keyboard.type(typed);
    await page.keyboard.press('Enter');
    await expect(page.getByRole('listbox')).toHaveCount(0);
  };
  await pick(/State of the plate/, 'TX');
  await pick(/Kind of vehicle/, 'Truck');
  await vehicle.getByRole('textbox', { name: 'Year' }).focus();
  await page.keyboard.type('2019');
  const press = async (question: string | RegExp, option: string | RegExp) => {
    await page
      .getByRole('radiogroup', { name: question })
      .getByRole('radio', { name: option, exact: typeof option === 'string' })
      .focus();
    await page.keyboard.press('Space');
  };
  await press('Did they take the vehicle?', 'Yes');
  await vehicle.getByRole('textbox', { name: 'Value of the vehicle, in dollars' }).focus();
  await page.keyboard.type('24000');
  await fillDateTime(page, 'Last seen', aMinute(4));
  await press('Do we know who did it?', 'We know who');
  await press(/ever have permission to use it/, 'No');
  await press(/Was any force or threat used/, 'No');
  await press(/chosen out of bias/, 'No');
  await expect(stateReport(page)).toContainText('Motor Vehicle Theft (240)');
  await expect(stateReport(page)).toContainText('The vehicle, stolen (7)');
  await keepsLayoutRules(page, 'the stolen vehicle page');

  await page.getByRole('textbox', { name: 'What you saw and did' }).focus();
  await page.keyboard.press('Control+End');
  await page.keyboard.type(' Glass was on the ground where it had stood.');
  await page.keyboard.press('Alt+s');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  expect(saves).toEqual([201]);
  // Neither the page's address nor what the browser keeps holds the plate.
  expect(page.url()).not.toContain(plate);
  expect(await page.evaluate(() => JSON.stringify([{ ...localStorage }, { ...sessionStorage }]))).not.toContain(plate);
  const state = await nibrsOf(page);
  expect(state.offenses).toMatchObject([
    { offenseCode: '240', details: { attemptedCompleted: 'C', biasMotivations: ['88'] } },
  ]);
  expect(state.property?.segments).toMatchObject([{ lossType: '7', stolenVehicles: 1 }]);
  noErrors();
});

test('an assault with family violence entered by keyboard alone goes in one save, and family violence is never answered for the officer', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  await page.goto('/app/incidents/start');
  await expect(page.getByRole('textbox', { name: 'Find a kind of report' })).toBeFocused();
  await page.keyboard.type('assault');
  await page
    .getByRole('link', { name: /^Assault or family violence/ })
    .first()
    .focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /Assault/ })).toBeVisible();
  const press = async (question: string | RegExp, option: string | RegExp) => {
    await page
      .getByRole('radiogroup', { name: question })
      .getByRole('radio', { name: option, exact: typeof option === 'string' })
      .focus();
    await page.keyboard.press('Space');
  };
  const pick = async (question: string | RegExp, typed: string) => {
    await page.getByRole('button', { name: question }).focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('listbox')).toBeVisible();
    await page.keyboard.type(typed);
    await page.keyboard.press('Enter');
  };
  const tick = async (question: string | RegExp, option: RegExp) => {
    await page.getByRole('group', { name: question }).getByRole('checkbox', { name: option }).focus();
    await page.keyboard.press('Space');
  };
  // Asked first, with nothing chosen ahead: a submit waits on it before anything else.
  const asked = page.getByRole('radiogroup', { name: 'Is this family violence?' });
  await expect(asked.getByRole('radio', { checked: true })).toHaveCount(0);
  await page.getByRole('button', { name: /^Save and (submit|open)/ }).focus();
  await page.keyboard.press('Enter');
  await expect(asked).toHaveAccessibleDescription(/Answer this before the report is submitted\./);
  expect(saves).toEqual([]);
  await press('Is this family violence?', /^Yes/);

  const last = `Assaulttest${[...String(Date.now())].map((d) => 'abcdefghij'[Number(d)]).join('')}`;
  for (const [first, role] of [
    ['Ana', /^Victim, and reported it/],
    ['Luis', /^Suspect/],
  ] as const) {
    await page.getByRole('button', { name: 'Add a person who is not on file' }).focus();
    await page.keyboard.press('Enter');
    await page.getByRole('textbox', { name: /^Last name/ }).focus();
    await page.keyboard.type(last);
    await page.getByRole('textbox', { name: 'First name' }).focus();
    await page.keyboard.type(first);
    await page.keyboard.press('Enter');
    await page.getByRole('button', { name: role }).first().focus();
    await page.keyboard.press('Enter');
  }
  await press('Do we know who did it?', 'We know who');
  await pick(/How does the victim know them/, 'Husband');
  await press('What did they do?', 'Hit, pushed or grabbed, with no weapon and no serious injury');
  await tick(/hurt\?$/, /^Minor injury/);
  await tick('Was a weapon or force used?', /^Hands, fists/);
  await fillDateTime(page, 'Occurred from', aMinute());

  // The rest of the section, the notice with its time among it; and what it says of a simple assault beside the choice.
  const section = page.getByRole('region', { name: 'Family violence' });
  await press(/^Written notice given to the victim/, 'No');
  await pick(/Why the notice was not given/, 'The victim is a child');
  await press(/^Breathing or circulation impeded/, 'Yes');
  await expect(page.getByText(/you answered that breathing or circulation was impeded/)).toBeVisible();
  await expect(stateReport(page)).toContainText('(13B)');
  await expect(section.getByRole('radiogroup', { name: /Children present/ })).toBeVisible();
  await press(/chosen out of bias/, 'No');
  await keepsLayoutRules(page, 'the assault page');

  await page.getByRole('textbox', { name: 'What you saw and did' }).focus();
  await page.keyboard.press('Control+End');
  await page.keyboard.type(' I saw a red mark on the arm.');
  await page.keyboard.press('Alt+s');
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  expect(saves).toEqual([201]);
  const state = await nibrsOf(page);
  expect(state.offenses).toMatchObject([
    { offenseCode: '13B', details: { attemptedCompleted: 'C', biasMotivations: ['88'], weapons: [{ code: '40' }] } },
  ]);
  expect(state.victims).toMatchObject([{ details: { injuries: ['M'], relationships: [{ code: 'SE' }] } }]);
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';
  const saved = await page.request.get(`/api/v1/incidents/${id}/family-violence`);
  expect(await saved.json()).toMatchObject({
    answer: 'Yes',
    victims: [{ roleLabel: 'Victim', noticeNotGiven: 'Child', breathingImpeded: true }],
  });
  noErrors();
});

test('an item whose serial number is on file is asked about, and the record on file is used', async ({ page }) => {
  const noErrors = watchForErrors(page, [409]);
  const saves = watchSaves(page);
  await signInAsVisitor(page, 'Patrol officer');
  const serial = aSerial();
  const created = await page.request.post('/api/v1/property', {
    headers: await antiforgery(page),
    data: {
      details: {
        propertyDescriptionCode: '07',
        isIdentifiable: true,
        serialNumber: serial,
        serialNumberState: 'Known',
        make: 'Lenovo',
        model: 'ThinkPad',
      },
    },
  });
  expect(created.status(), await created.text()).toBe(201);
  const item = (await created.json()) as { id: string; recordNumber: number };

  await page.goto('/app/incidents/start');
  await page.getByRole('link', { name: /Vehicle burglary/ }).click();
  await page
    .getByRole('radiogroup', { name: 'Was anything taken?' })
    .getByRole('radio', { name: 'Yes', exact: true })
    .check({ force: true });
  await taken(page)
    .getByRole('button', { name: /Kind of item/ })
    .click();
  await page.getByRole('option', { name: /^Computer Hardware/ }).click();
  await taken(page).getByRole('textbox', { name: 'Value, in dollars' }).fill('700');
  // Marked with a space and in small letters: the same number to the index.
  await taken(page)
    .getByRole('textbox', { name: 'Serial number' })
    .fill(`${serial.slice(0, 5)} ${serial.slice(5)}`);
  await taken(page).getByRole('button', { name: 'Add the item' }).click();
  await page.getByRole('button', { name: /^Save as draft/ }).click();

  const asked = page.getByRole('region', { name: 'Before this is saved: 1 question' });
  await expect(asked.getByRole('heading', { name: /^Before this is saved/ })).toBeFocused();
  // The number itself is on the page's list and not in the question.
  await expect(asked).not.toContainText(serial);
  await keepsLayoutRules(page, 'the question about an item');
  await asked.getByRole('button', { name: new RegExp(`^Use this one for .*: No\\. ${item.recordNumber},`) }).click();
  await asked.getByRole('button', { name: 'Save as draft with these answers' }).click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
  expect(saves).toEqual([409, 201]);
  const id = new URL(page.url()).pathname.split('/').pop() ?? '';
  const property = await (await page.request.get(`/api/v1/incidents/${id}/property`)).text();
  expect(property).toContain(item.id);
  noErrors();
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 } });

  test('a type is started by touch, the page fits the width, and the report is saved and submitted', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    const saves = watchSaves(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /Other information report/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Other information report/ })).toBeVisible();
    expect(await fits()).toBe(true);

    await page.getByRole('textbox', { name: 'Description' }).fill(`Information taken at the desk, ${Date.now()}`);
    await fillDateTime(page, 'Occurred from', aMinute());
    await chooseFirst(page, 'Location', 'Ave');
    await expect(page.getByRole('button', { name: 'Clear the location' })).toBeVisible();

    // Somebody who was seen and not identified. Typed in and not added, they hold the save.
    await page.getByRole('button', { name: 'Add somebody not identified' }).tap();
    expect(await fits()).toBe(true);
    await page.getByRole('textbox', { name: 'Estimated age, from' }).fill('30');
    await page.getByRole('button', { name: 'Save and submit' }).tap();
    await expect(page.getByText(/this person is not on the report/)).toBeFocused();
    expect(saves).toEqual([]);
    await page.getByRole('button', { name: 'Add to the report' }).tap();
    await page.getByRole('button', { name: /Role of Unidentified person/ }).tap();
    await page.getByRole('option', { name: 'Witness' }).tap();

    await page.getByRole('textbox', { name: 'What you saw and did' }).fill('I wrote down what the caller told me.');
    await page.getByRole('button', { name: 'Save and submit' }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    await expect(page.getByRole('region', { name: /^Supervisor review/ })).toContainText('Waiting for review');
    expect(saves).toEqual([201]);
    noErrors();
  });

  test('a vehicle burglary is entered by touch, and waits for the bias answer before it is submitted', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    const saves = watchSaves(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const choose = (question: string | RegExp, option: string) =>
      page
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: new RegExp(`^${option}$`) })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /Vehicle burglary/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Vehicle burglary/ })).toBeVisible();
    await fillDateTime(page, 'Last seen fine', aMinute());
    await fillDateTime(page, 'Found', aMinute(90));
    await chooseFirst(page, 'Location', 'Ave');
    await expect(page.getByRole('button', { name: 'Clear the location' })).toBeVisible();
    await page.getByRole('textbox', { name: 'Description' }).fill(`Nothing taken, ${Date.now()}`);
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await choose('Was anything taken?', 'No');
    await expect(stateReport(page)).toContainText('Nothing taken: None (1)');
    await expect(page.getByRole('textbox', { name: 'What you saw and did' })).toHaveValue(
      /^Nothing was reported taken from a vehicle parked at .+ between .+ and .+\. No suspect was seen\.$/,
    );
    expect(await fits()).toBe(true);
    await keepsLayoutRules(page, 'the vehicle burglary page on a phone');

    await page.getByRole('button', { name: 'Save and submit' }).tap();
    await expect(page.getByText('Answer this before the report is submitted.')).toBeVisible();
    await choose(/chosen out of bias/, 'No');
    await page.getByRole('button', { name: 'Save and submit' }).tap();
    await expect(page.getByRole('textbox', { name: 'What you saw and did' })).toBeFocused();
    await expect(page.getByText(/^Add what you saw and did\./)).toBeVisible();
    expect(saves).toEqual([]);
    noErrors();
  });

  test('a vehicle burglary kept as a draft shows what was filled in, follows an item found missing later, and the submit is its check', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const choose = (question: string | RegExp, option: string) =>
      page
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: new RegExp(`^${option}$`) })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    // On file already: on a draft, an item is chosen from the property index.
    const serial = aSerial();
    const filed = await page.request.post('/api/v1/property', {
      headers: await antiforgery(page),
      data: {
        details: {
          propertyDescriptionCode: '07',
          isIdentifiable: true,
          serialNumber: serial,
          serialNumberState: 'Known',
          make: 'Lenovo',
        },
      },
    });
    expect(filed.status(), await filed.text()).toBe(201);

    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /Vehicle burglary/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Vehicle burglary/ })).toBeVisible();
    await fillDateTime(page, 'Last seen fine', aMinute());
    await fillDateTime(page, 'Found', aMinute(90));
    await chooseFirst(page, 'Location', 'Ave');
    await expect(page.getByRole('button', { name: 'Clear the location' })).toBeVisible();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await choose('Was anything taken?', 'No');
    await choose(/chosen out of bias/, 'No');
    await page.getByRole('button', { name: /^Save as draft/ }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    await expect(page.getByText('You are editing')).toBeAttached();

    // Open, with each answer nobody chose marked, and nothing to close it until the check.
    const state = page.getByRole('region', { name: /^NIBRS/ }).first();
    await expect(state).toContainText('Some of these were filled in from the type. Check them.');
    await expect(state).toContainText(/Attempted\s+filled in, check it/);
    await expect(state).toContainText(/Not Applicable\s+usual answer, check it/);
    await expect(state.getByRole('button', { name: /(Open|Close) NIBRS/ })).toHaveCount(0);
    expect(await fits()).toBe(true);
    await keepsLayoutRules(page, 'a draft with its answers filled in, on a phone');

    // The narrative starts from the entries, which alone are none.
    const narratives = page.getByRole('region', { name: 'Narratives' });
    await narratives.getByRole('button', { name: 'Start from the entries' }).tap();
    const narrative = narratives.getByRole('textbox', { name: /^Narrative/ });
    await expect(narrative).toHaveValue(
      /^Nothing was reported taken from a vehicle parked at .+ between .+ and .+\. No suspect was seen\.$/,
    );
    await expect(narrative).toBeFocused();
    await narratives.getByRole('button', { name: 'Add narrative' }).tap();
    await expect(narrative).toHaveAccessibleDescription(/Add what you saw and did\./);
    await narrative.press('Control+End');
    await page.keyboard.type(' The rear window was broken.');
    await narratives.getByRole('button', { name: 'Add narrative' }).tap();
    await expect(narratives.getByRole('article')).toContainText('No suspect was seen. The rear window was broken.');

    // The owner finds a laptop missing: what was filled in as an attempt with nothing taken follows it.
    await page.getByRole('button', { name: 'Add property' }).tap();
    const property = page.getByRole('region', { name: 'Property', exact: true });
    const add = property.getByRole('region', { name: 'Add property to the report' });
    await focusInView(add.getByRole('combobox', { name: /Item in the property index/ }));
    await page.keyboard.type(serial);
    // The list widens and moves as its answer arrives. A tap tried meanwhile scrolls the page and tries again, and a scroll
    // closes the list.
    const laptop = page.getByRole('option', { name: /Lenovo/ }).first();
    await standsStill(laptop);
    await laptop.tap();
    await add.getByRole('button', { name: /Role on this report/ }).tap();
    await page.getByRole('option', { name: 'Stolen' }).tap();
    await add.getByRole('button', { name: 'Put on the report' }).tap();
    await expect(property).toContainText(
      'Updated after your change: attempted is now completed; the property answer "None" is taken off.',
    );
    await expect(state).toContainText(/Completed\s+filled in, check it/);

    // Submitting is the check, and says so where it is pressed.
    await page.getByRole('button', { name: /^Save/ }).tap();
    const review = page.getByRole('region', { name: /^Supervisor review/ });
    await expect(review).toContainText('Submitting the report records that you checked them.');
    await expect(review).toContainText('completed;');
    expect(await fits()).toBe(true);
    await review.getByRole('button', { name: 'Submit for review' }).tap();
    await expect(review).toContainText('Waiting for review');
    await expect(state).toContainText(/Filled in from the type, checked by .+ C[SD]T\./);
    await expect(state).not.toContainText('check it');
    const { offenses } = await nibrsOf(page);
    expect(offenses).toMatchObject([{ offenseCode: '23F', details: { attemptedCompleted: 'C' } }]);
    noErrors();
  });

  test('an assault fits a phone, and family violence stays answered when the type is changed to a theft', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const chooseIn = (question: string | RegExp, option: string | RegExp) =>
      page
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: typeof option === 'string' ? new RegExp(`^${option}$`) : option })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /Assault or family violence/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Assault/ })).toBeVisible();
    await chooseIn('Is this family violence?', /^It may be/);
    await chooseIn('What did they do?', /^Used or showed a weapon/);
    await expect(page.getByRole('region', { name: 'Family violence' })).toBeVisible();
    await expect(stateReport(page)).toContainText('(13A)');
    expect(await fits()).toBe(true);
    await keepsLayoutRules(page, 'the assault page on a phone');

    await page.getByRole('button', { name: 'Change type' }).tap();
    await page
      .getByRole('dialog', { name: 'Change type' })
      .getByRole('button', { name: /^Theft/ })
      .tap();
    await expect(page.getByRole('heading', { level: 1, name: /Theft/ })).toBeVisible();
    const section = page.getByRole('region', { name: 'Family violence' });
    await expect(section.getByRole('radio', { name: /^It may be/ })).toBeChecked();
    await expect(page.getByText(/What you answered about an assault is kept on this page/)).toBeVisible();
    expect(await fits()).toBe(true);
    noErrors();
  });

  test('vandalism fits a phone, with what was damaged and its cost', async ({ page }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const chooseIn = (question: string | RegExp, option: string) =>
      page
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: new RegExp(`^${option}$`) })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /^Vandalism/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Vandalism/ })).toBeVisible();
    await fillDateTime(page, 'When it happened, or last seen fine', aMinute(3));
    await chooseIn('Do we know who did it?', 'Nobody saw anyone');
    await chooseIn(/chosen out of bias/, 'No');
    const damaged = page.getByRole('region', { name: 'What was damaged' });
    await damaged.getByRole('button', { name: /Kind of thing/ }).tap();
    await page.getByRole('option', { name: /^Automobiles/ }).tap();
    await damaged.getByRole('textbox', { name: 'Cost to repair or replace, in dollars' }).fill('450');
    await keepsLayoutRules(page, 'the vandalism page on a phone');
    await damaged.getByRole('button', { name: 'Add the item' }).tap();
    await expect(stateReport(page)).toContainText('Completed (C)');
    expect(await fits()).toBe(true);
    await page.getByRole('button', { name: /^Save as draft/ }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    const state = await nibrsOf(page);
    expect(state.offenses).toMatchObject([{ offenseCode: '290', details: { attemptedCompleted: 'C' } }]);
    expect(state.property?.segments?.map((segment) => segment.lossType)).toEqual(['4']);
    noErrors();
  });

  test('a stolen trailer fits a phone, found again, and is a theft that counts no stolen vehicle', async ({ page }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const chooseIn = (question: string | RegExp, option: string) =>
      page
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: new RegExp(`^${option}$`) })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /^Stolen vehicle/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Stolen vehicle/ })).toBeVisible();
    const vehicle = page.getByRole('region', { name: 'The vehicle' });
    await vehicle.getByRole('button', { name: 'Enter it as a new vehicle' }).tap();
    await vehicle.getByRole('button', { name: /Kind of vehicle/ }).tap();
    const trailer = page.getByRole('option', { name: /^Trailer/ });
    await standsStill(trailer);
    await trailer.tap();
    // The makes run to thousands. Low on the page the list opens upwards, behind the header: the page must stay where it is, or the
    // list closes and what was typed goes with it.
    const make = vehicle.getByRole('combobox', { name: 'Make' });
    await make.evaluate((box) => window.scrollBy(0, box.getBoundingClientRect().top - 450));
    await make.tap();
    await page.keyboard.type('ford');
    await expect(make).toHaveValue('ford');
    const ford = page.getByRole('option', { name: 'FORD (ALSO SEE' });
    await standsStill(ford);
    await ford.tap();
    await expect(make).toHaveValue(/^FORD/);
    await chooseIn('Did they take the vehicle?', 'Yes');
    await chooseIn('Has it been found?', 'Yes');
    await vehicle.getByLabel(/^Date it was found/).fill('2026-01-02');
    await fillDateTime(page, 'Last seen', aMinute(5));
    await chooseIn('Do we know who did it?', 'Nobody saw anyone');
    await keepsLayoutRules(page, 'the stolen vehicle page on a phone');
    expect(await fits()).toBe(true);
    await expect(stateReport(page)).toContainText('All Other Larceny (23H)');
    await page.getByRole('button', { name: /^Save as draft/ }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    const state = await nibrsOf(page);
    expect(state.offenses).toMatchObject([{ offenseCode: '23H', details: { attemptedCompleted: 'C' } }]);
    expect(state.property?.segments?.map((segment) => segment.lossType).sort()).toEqual(['5', '7']);
    // The trailer itself is on the report too, in a role.
    await expect(page.getByRole('region', { name: 'Vehicles' }).first()).toContainText('Victim Vehicle');
    noErrors();
  });

  test('a fraud fits a phone, online, with the money and the card that was used', async ({ page }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const chooseIn = (question: string | RegExp, option: string) =>
      page
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: new RegExp(`^${option}$`) })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /^Fraud or identity theft/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Fraud or identity theft/ })).toBeVisible();
    await chooseIn('What kind of fraud?', 'A card or a cash machine');
    // The demo's agency is in Texas, whose law says what such a report holds.
    await expect(
      page.getByText(/what the investigation found \(Code of Criminal Procedure art\. 2A\.201\)/),
    ).toBeVisible();
    await fillDateTime(page, 'When it happened, or began', aMinute(3));
    await chooseIn('Kind of place', 'Online');
    await chooseIn('Do we know who did it?', 'Nobody saw anyone');
    await chooseIn(/chosen out of bias/, 'No');
    await chooseIn('Did they get the money or the goods?', 'Yes');
    const lost = page.getByRole('region', { name: 'What was lost' });
    const kind = lost.getByRole('button', { name: /Kind of item/ });
    await kind.tap();
    await page.getByRole('option', { name: /^Credit/ }).tap();
    await expect(lost.getByRole('textbox')).toHaveCount(0);
    await lost.getByRole('button', { name: 'Add the item' }).tap();
    await lost.getByRole('button', { name: 'Another item' }).tap();
    await kind.tap();
    await page.getByRole('option', { name: /^Money/ }).tap();
    await lost.getByRole('textbox', { name: 'How much, in dollars' }).fill('450');
    await keepsLayoutRules(page, 'the fraud page on a phone');
    await lost.getByRole('button', { name: 'Add the item' }).tap();
    await expect(stateReport(page)).toContainText('Completed (C)');
    expect(await fits()).toBe(true);
    await page.getByRole('button', { name: /^Save as draft/ }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    const state = await nibrsOf(page);
    expect(state.offenses).toMatchObject([
      { offenseCode: '26B', details: { attemptedCompleted: 'C', locationType: '58' } },
    ]);
    expect(state.property?.segments?.map((segment) => segment.lossType)).toEqual(['7']);
    noErrors();
  });

  test('drug equipment fits a phone, waits for what they were doing with it, and is kept as a draft', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const chooseIn = (question: string | RegExp, option: string) =>
      page
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: new RegExp(`^${option}$`) })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /^Drugs or weapon found/ }).tap();
    const found = page.getByRole('region', { name: 'What was found' });
    await found.getByRole('button', { name: 'Add a drug' }).tap();
    await keepsLayoutRules(page, 'a drug typed in on a phone');
    expect(await fits()).toBe(true);
    await found.getByRole('button', { name: 'Don’t add it' }).tap();
    await found.getByRole('button', { name: 'Add drug equipment' }).tap();
    await found.getByRole('button', { name: 'Add this equipment' }).tap();
    await fillDateTime(page, 'When it was found', aMinute(3));
    await chooseIn('Do we know who had it?', 'Nobody was there, and nobody was seen');
    await chooseIn(/done out of bias/, 'No');
    await page.getByRole('button', { name: /^Save and submit/ }).tap();
    const doing = found.getByRole('group', { name: 'What were they doing with the drug equipment?' });
    await expect(doing).toBeFocused();
    await expect(doing).toContainText('Answer this before the report is submitted.');
    await doing.locator('label').filter({ hasText: 'Had it, or hid it' }).tap();
    await keepsLayoutRules(page, 'the page of drugs or a weapon on a phone');
    expect(await fits()).toBe(true);
    await page.getByRole('button', { name: /^Save as draft/ }).tap();
    await page.getByRole('link', { name: 'Open the report' }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    expect((await nibrsOf(page)).offenses.map((o) => o.offenseCode)).toEqual(['35B']);
    noErrors();
  });

  test('a missing person fits a phone, with the two hours after the report and no word of an entry made', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const last = `Missingtest${[...String(Date.now())].map((d) => 'abcdefghij'[Number(d)]).join('')}`;
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /^Missing person/ }).tap();
    const reminder = page.getByRole('region', { name: '2 hours from the report' });
    await expect(reminder).toContainText('63.00905(a)');
    await expect(reminder).toContainText('63.009(a)');
    await fillDateTime(page, 'Reported on', '2026-01-05T23:15');
    await expect(reminder).toContainText('01:15');

    // Nobody is missing yet, so it does not go to review.
    await page.getByRole('textbox', { name: 'Description', exact: true }).fill('Did not come home from school');
    await page.getByRole('button', { name: /^Save and submit/ }).tap();
    await expect(page.getByText(/Not submitted yet: say who is missing/)).toBeFocused();

    await page.getByRole('button', { name: 'Add a person who is not on file' }).tap();
    await page.getByRole('textbox', { name: /^Last name/ }).fill(last);
    await page.getByRole('textbox', { name: 'First name' }).fill('Ada');
    await page.getByLabel('Date of birth').first().fill('2015-03-04');
    await page.getByRole('button', { name: 'Add to the report' }).tap();
    await page.getByRole('button', { name: new RegExp(`^Missing ?: ${last}, Ada`) }).tap();
    await expect(reminder).not.toContainText('63.009(a)');
    await page.getByRole('textbox', { name: 'Description and clothing at the time' }).fill('Red hoodie, gray backpack');
    await fillDateTime(page, 'Last seen', '2026-01-05T15:30');
    await keepsLayoutRules(page, 'the page of a missing person on a phone');
    expect(await fits()).toBe(true);

    await page.getByRole('button', { name: /^Save as draft/ }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    const id = new URL(page.url()).pathname.split('/').pop() ?? '';
    const { people } = (await (await page.request.get(`/api/v1/incidents/${id}/persons`)).json()) as {
      people: { roleValue: string; descriptionAtTime: string }[];
    };
    expect(people).toMatchObject([{ roleValue: 'MissingPerson', descriptionAtTime: 'Red hoodie, gray backpack' }]);
    expect((await nibrsOf(page)).offenses).toEqual([]);
    noErrors();
  });

  test('a shoplifting fits a phone, and a draft started as a vehicle burglary is changed to a theft', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page);
    const fits = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    const chooseIn = (within: Page | Locator, question: string | RegExp, option: string | RegExp) =>
      within
        .getByRole('radiogroup', { name: question })
        .locator('label')
        .filter({ hasText: typeof option === 'string' ? new RegExp(`^${option}$`) : option })
        .tap();
    await signInAsVisitor(page, 'Patrol officer');
    await page.goto('/app/incidents/start');
    await page.getByRole('link', { name: /Vehicle burglary/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Vehicle burglary/ })).toBeVisible();

    // Before anything is saved: the page asks what the other type asks, and what was entered stays.
    const description = `Taken from the counter, ${Date.now()}`;
    await page.getByRole('textbox', { name: 'Description' }).fill(description);
    await page.getByRole('button', { name: 'Change type' }).tap();
    const onPage = page.getByRole('dialog', { name: 'Change type' });
    expect(await fits()).toBe(true);
    await onPage.getByRole('button', { name: /^Theft/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Theft/ })).toBeVisible();
    await expect(page.getByRole('textbox', { name: 'Description' })).toHaveValue(description);
    await chooseIn(page, 'What kind of theft?', /shop/i);
    await chooseIn(page, /^Was any force or threat used/, 'No');
    await expect(stateReport(page)).toContainText('(23C)');
    expect(await fits()).toBe(true);
    await keepsLayoutRules(page, 'the theft page on a phone');

    // Back to the burglary, and saved as one.
    await page.getByRole('button', { name: 'Change type' }).tap();
    await onPage.getByRole('button', { name: /^Vehicle burglary/ }).tap();
    await expect(page.getByRole('heading', { level: 1, name: /Vehicle burglary/ })).toBeVisible();
    await fillDateTime(page, 'Last seen fine', aMinute());
    await fillDateTime(page, 'Found', aMinute(90));
    await chooseIn(page, 'Do we know who did it?', 'Nobody saw anyone');
    await chooseIn(page, 'Was anything taken?', 'No');
    await chooseIn(page, /chosen out of bias/, 'No');
    await page.getByRole('button', { name: /^Save (as )?draft/ }).tap();
    await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}/);
    expect((await nibrsOf(page)).offenses).toMatchObject([{ offenseCode: '23F' }]);
    // A draft of a crime opens with its type's parts open, also those with nothing in them (E11).
    await expect(page.getByRole('button', { name: 'Add property' })).toBeVisible();
    await expect(page.getByRole('textbox', { name: /^Narrative/ })).toBeVisible();

    await page.getByRole('button', { name: 'Change type' }).tap();
    const onDraft = page.getByRole('dialog', { name: 'Change type' });
    await onDraft.getByRole('button', { name: /Type of report/ }).tap();
    await page.getByRole('option', { name: 'Theft', exact: true }).tap();
    // Nothing is sent before the kind of theft is known.
    await onDraft.getByRole('button', { name: 'Change type' }).tap();
    await expect(onDraft.getByText('Answer this before the type is changed.')).toBeVisible();
    await chooseIn(onDraft, 'What kind of theft?', /building/i);
    await expect(onDraft.getByText('23F', { exact: false }).first()).toBeVisible();
    await expect(onDraft.getByText('23D', { exact: false }).first()).toBeVisible();
    expect(await fits()).toBe(true);
    await keepsLayoutRules(page, 'the change of a draft on a phone');
    await onDraft.getByRole('button', { name: 'Change type' }).tap();
    await expect(page.getByText('This report is now: Theft')).toBeVisible();
    await expect(onDraft).toBeHidden();
    const state = await nibrsOf(page);
    // The officer's own answer moved to the new offense.
    expect(state.offenses).toMatchObject([{ offenseCode: '23D', details: { biasMotivations: ['88'] } }]);
    noErrors();
  });
});
