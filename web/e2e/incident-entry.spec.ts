// A report entered by type (roadmap 4.13, entry by type, E7 to E11 and E19 to E22): "What happened?", the type's own
// page, and the one save. Driven by role and name, by the keyboard alone, and again on a phone's width.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { antiforgery, chooseFirst, fillDateTime, signInAsVisitor, watchForErrors } from './helpers';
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
  const lacks = page.getByRole('region', { name: /^Before you submit this report for review, add:/ });
  await expect(lacks.getByRole('link', { name: 'a location' })).toBeVisible();
  // Opened for editing, as a draft is after Create.
  await expect(page.getByText('You are editing')).toBeVisible();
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
    // Another minute of the year before in every run: the same place at the same time is asked about, as it should be.
    const minute = new Date(Date.UTC(2025, 0, 1) + (Date.now() % 500_000) * 60_000).toISOString().slice(0, 16);
    await fillDateTime(page, 'Occurred from', minute);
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
});
