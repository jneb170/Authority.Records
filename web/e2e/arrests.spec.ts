import { readFile } from 'node:fs/promises';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import {
  attachDiagnostics,
  createArrest,
  createIncident,
  fillDateTime,
  focusInView,
  signInAsVisitor,
  waitUntilSearchable,
  watchForErrors,
} from './helpers';

async function openArrests(page: Page) {
  await page.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Arrests' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Arrests' })).toBeVisible();
}

/** Every request URL the page sends, to check that no identifier travels in one. */
function recordUrls(page: Page) {
  const urls: string[] = [];
  page.on('request', (r) => urls.push(r.url()));
  return urls;
}

test('the suspect name travels in a POST body and never in an address, Back restores it, and an SSN is never searched', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  const urls = recordUrls(page);
  const searches: { method: string; body: string }[] = [];
  page.on('request', (r) => {
    if (new URL(r.url()).pathname === '/api/v1/arrests/search')
      searches.push({ method: r.method(), body: r.postData() ?? '' });
  });
  await signInAsVisitor(page);
  await openArrests(page);

  const suspect = page.getByRole('searchbox', { name: 'Suspect name contains' });
  await suspect.fill('Reyes');
  await expect(page.locator('[role="row"][data-href]').first()).toContainText('Reyes');
  // #342: the name is in the search's POST body, and in no URL, the page's or a request's.
  expect(searches.some((s) => s.method === 'POST' && s.body.includes('Reyes'))).toBe(true);
  expect(page.url()).not.toContain('Reyes');
  expect(urls.filter((u) => /Reyes/.test(u))).toEqual([]);

  const arrested = page.getByRole('columnheader', { name: /Arrested at/ });
  await arrested.click();
  await expect(page).toHaveURL(/sort=arrestedat/);
  await expect(arrested).toHaveAttribute('aria-sort', /ascending|descending/);
  await expect(page).not.toHaveURL(/Reyes/);

  // Back restores the list with its search, which the history entry holds.
  await page.goBack();
  await expect(page).not.toHaveURL(/sort=arrestedat/);
  await expect(suspect).toHaveValue('Reyes');
  await expect(page.locator('[role="row"][data-href]').first()).toContainText('Reyes');

  await suspect.fill('123-45-6789');
  await expect(page.getByText(/never searched here/)).toBeVisible();
  await page.getByRole('button', { name: 'Search' }).click();
  await expect(page).not.toHaveURL(/6789/);
  expect(urls.filter((u) => /6789/.test(u))).toEqual([]);
  expect(searches.filter((s) => /6789/.test(s.body))).toEqual([]);

  await page.getByRole('button', { name: 'Clear' }).click();
  await expect(suspect).toHaveValue('');
  noErrors();
});

test('keyboard only: modify, a client error in the summary, then a save that is read back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  await page.goto(`/app/arrests/by-number/${arrest.recordNumber}`);
  await expect(page).toHaveURL(new RegExp(`/app/arrests/${arrest.id}$`));
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();

  await page.keyboard.press('F2');
  await expect(page.getByText('You are editing')).toBeVisible();
  const last = page.getByRole('textbox', { name: /Last name/ });
  const original = await last.inputValue();
  await last.fill(' ');
  await page.keyboard.press('Alt+s');
  const summary = page.getByRole('alert').filter({ hasText: 'needs attention' });
  await expect(summary).toBeFocused();
  await summary.getByRole('link', { name: /Last or business name/ }).click();
  await expect(last).toBeFocused();

  await last.fill(original);
  const number = `E2E-${Date.now() % 1_000_000}`;
  await page.getByRole('textbox', { name: 'Arrest number' }).fill(number);
  await page.getByRole('textbox', { name: 'Place of birth' }).fill('Plano, TX');
  await page.keyboard.press('Alt+s');
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  await expect(page.getByRole('textbox', { name: 'Arrest number' })).toHaveValue(number);
  await expect(page.getByRole('textbox', { name: 'Place of birth' })).toHaveValue('Plano, TX');
  noErrors();
});

test('the SSN is only ever the mask: replaced, saved, and never in a URL or on the page', async ({ page }) => {
  const noErrors = watchForErrors(page);
  const urls = recordUrls(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  await page.goto(`/app/arrests/${arrest.id}`);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const replace = page.getByRole('button', { name: 'Replace' });
  if (await replace.isVisible()) await replace.click();
  await page.getByRole('textbox', { name: 'SSN' }).fill('123-45-6780');
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  await expect(page.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-6780');
  await expect(page.locator('body')).not.toContainText('123-45-6780');
  expect(urls.filter((u) => /123-?45-?6780/.test(u))).toEqual([]);
  noErrors();
});

test('releasing with unsaved changes asks first', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  await page.goto(`/app/arrests/${arrest.id}`);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await page.getByRole('textbox', { name: 'Arrest number' }).fill('NOT-SAVED');
  await page.getByRole('button', { name: /^Release/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Discard your changes?' });
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Discard and release' }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await expect(page.getByRole('textbox', { name: 'Arrest number' })).not.toHaveValue('NOT-SAVED');
  noErrors();
});

test('an arrest another user is editing is read only and says so', async ({ browser }) => {
  const a = await (await browser.newContext()).newPage();
  const b = await (await browser.newContext()).newPage();
  await signInAsVisitor(a);
  const arrest = await createArrest(a);
  await a.goto(`/app/arrests/${arrest.id}`);
  await a.getByRole('button', { name: /^Modify/ }).click();
  await expect(a.getByText('You are editing')).toBeVisible();

  await signInAsVisitor(b);
  await b.goto(`/app/arrests/${arrest.id}`);
  await expect(b.getByText(/Read only while/)).toBeVisible();
  await expect(b.getByRole('textbox', { name: 'Arrest number' })).toHaveAttribute('readonly', '');
  // Modify stays offered (#265): the server refuses it, the refusal names the holder, and the form stays read only.
  await b.getByRole('button', { name: /^Modify/ }).click();
  await expect(b.getByText('Could not lock the record')).toBeVisible();
  await expect(b.getByText(/is editing this arrest/)).toBeVisible();
  await expect(b.getByRole('textbox', { name: 'Arrest number' })).toHaveAttribute('readonly', '');
  await expect(b.getByRole('button', { name: /^Save/ })).toHaveCount(0);
  await a.getByRole('button', { name: /^Release/ }).click();
});

test('a closed arrest cannot be modified', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/arrests?status=%22Closed%22');
  await page.locator('[role="row"][data-href]').first().click();
  await expect(page.getByText('This arrest is closed, so it can no longer be edited.')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toHaveCount(0);
  noErrors();
});

test('links an incident and changes the arrestee in Modify, saved together and read back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  const incident = await createIncident(page);
  await page.goto(`/app/arrests/${arrest.id}`);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  // Another arrestee first (the page is read top to bottom): their details come from the name record on save.
  const arresteeSearch = page.getByRole('combobox', { name: 'Change the arrestee' });
  await focusInView(arresteeSearch);
  await page.keyboard.type('Reyes');
  await page.getByRole('option', { name: /Reyes/ }).first().click();
  await expect(page.getByText(/Will be copied from Reyes/)).toBeVisible();

  // Link an incident from the search.
  // Focus, then type as a user does: fill() can scroll the page, and React Aria closes a popover when it scrolls.
  const incidentSearch = page.getByRole('combobox', { name: 'Link an incident' });
  // Scrolled into view first: the page scrolling once the list is open would close it.
  await focusInView(incidentSearch);
  // By the word only its description has: the test's own Draft incident, which no review holds (#250 refuses links to
  // a report under review), and the one option the search can return. Asserted by its ID, never by position.
  // What the picker's own search answered, attached on failure with the create's answer and the signed-in user: an
  // empty answer is the server, an item not shown the picker.
  const answered = page
    .waitForResponse((r) => r.url().includes('/api/v1/incidents/search') && r.url().includes(incident.token))
    .catch(() => undefined);
  const option = page.getByRole('option').filter({ hasText: `ID ${incident.recordNumber}` });
  let typed = false;
  try {
    await waitUntilSearchable(page, incident);
    typed = true;
    await page.keyboard.type(incident.token);
    await expect(option).toBeVisible();
  } catch (e) {
    const r = typed ? await answered : undefined;
    await attachDiagnostics(page, {
      'POST /incidents (the test incident)': incident.createAnswer,
      "The picker's incident search": r
        ? `${r.status()} ${r.url()}\n${await r.text()}`
        : typed
          ? 'No search response with the term was seen.'
          : 'Not typed: the search never returned the incident.',
    });
    throw e;
  }
  await expect(option).not.toContainText('Waiting for review');
  // Chosen with a click, as the incident screens' tests do; the component tests choose with the keyboard.
  await option.click();
  await expect(page.getByText('To be linked on save')).toBeVisible();

  // Focus is still in the picker, which keeps its keys (the shortcuts leave them to it), so Save is pressed.
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  const linked = page.getByRole('list', { name: 'Incidents this arrest is linked to' });
  await expect(linked.getByRole('link', { name: incident.label })).toBeVisible();
  await expect(page.locator('[data-record-summary]')).toContainText('Reyes');
  noErrors();
});

test('adds a charge and sets the location in Modify, saved together and read back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  // Taken from the API, so the test does not depend on which charges and locations were seeded.
  const charges = (await (await page.request.get('/api/v1/charges?q=theft&effectiveOn=2026-11-20')).json()) as {
    id: string;
    offenseName: string;
  }[];
  const charge = charges[0];
  expect(charge, 'a charge matching "theft" in effect on the arrest date').toBeDefined();
  const locations = (await (await page.request.get('/api/v1/locations?Page=1&PageSize=1')).json()) as {
    items: { id: string; recordNumber: number; streetLine?: string | null }[];
  };
  const location = locations.items[0];
  expect(location?.streetLine, 'a seeded location with a street line').toBeTruthy();

  await page.goto(`/app/arrests/${arrest.id}`);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const locationSearch = page.getByRole('combobox', { name: 'Location' });
  await focusInView(locationSearch);
  // The house number: the address search matches one part of the address, and the option is told by its ID.
  await page.keyboard.type((location?.streetLine ?? '').split(' ')[0] ?? '');
  await page
    .getByRole('option')
    .filter({ hasText: `ID ${location?.recordNumber}` })
    .click();

  const chargeSearch = page.getByRole('combobox', { name: 'Add a charge' });
  await focusInView(chargeSearch);
  await page.keyboard.type(charge?.offenseName ?? '');
  await page
    .getByRole('option', { name: new RegExp((charge?.offenseName ?? '').replace(/[.*+?^${}()|[\]\\]/g, '\\$&')) })
    .first()
    .click();
  await expect(page.getByText('To be added on save')).toBeVisible();
  const list = page.getByRole('list', { name: 'Charges on this arrest' });
  await list.getByRole('textbox', { name: 'Counts' }).fill('3');
  await list.getByLabel('Offense date', { exact: true }).fill('2026-11-18');
  await list.getByRole('button', { name: /Family violence/ }).click();
  await page.getByRole('option', { name: 'No', exact: true }).click();

  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  // By its line: a charge that may go on a citation has a tag beside its name.
  await expect(list.getByRole('listitem').filter({ hasText: charge?.offenseName ?? '' })).toBeVisible();
  await expect(list.getByText('3 counts · Offense date Nov 18, 2026 · Not family violence')).toBeVisible();
  await expect(page.getByRole('link', { name: location?.streetLine ?? '' })).toBeVisible();
  noErrors();
});

for (const [width, height] of [
  [1280, 800],
  [390, 844],
] as const)
  test(`records the booking and tracking numbers without Modify, and warns before a numbered charge goes, at ${width} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    const noErrors = watchForErrors(page, [422]);
    await signInAsVisitor(page);
    const charges = (await (await page.request.get('/api/v1/charges?q=burglary&effectiveOn=2026-11-20')).json()) as {
      id: string;
      offenseName: string;
      levelLabel?: string | null;
    }[];
    const felony = charges.find((c) => c.levelLabel?.startsWith('Felony') || c.levelLabel?.startsWith('State jail'));
    expect(felony, 'a burglary the state is to be told of').toBeDefined();
    const arrest = await createArrest(page, { charges: [{ chargeId: felony?.id, counts: 2 }] });
    await page.goto(`/app/arrests/${arrest.id}`);
    const numbers = page.getByRole('region', { name: 'Booking and tracking numbers' });
    await expect(numbers.getByText(/^Tracking number \(TRN\) missing\. The arrest report is due/)).toBeVisible();

    await numbers.getByRole('button', { name: 'Edit the numbers' }).click();
    await expect(numbers.getByRole('textbox', { name: 'Booking number' })).toBeFocused();
    await page.keyboard.type('26-00118');
    await numbers.getByRole('textbox', { name: 'Tracking number (TRN)' }).fill('1234567890');
    await numbers.getByRole('textbox', { name: /^TRS, charge 1/ }).fill('A001, A002');
    await numbers.getByRole('button', { name: 'Save the numbers' }).click();
    await expect(numbers.getByRole('link', { name: /^Tracking number \(TRN\): That TRN/ })).toBeVisible();
    await numbers.getByRole('textbox', { name: 'Tracking number (TRN)' }).fill('123 456 789 X');
    await page.keyboard.press('Enter');
    await expect(numbers.getByText('The numbers are saved.')).toBeVisible();
    await expect(numbers.getByText('123456789X')).toBeVisible();
    await expect(numbers.getByText(/missing/)).toHaveCount(0);

    // The numbers moved nothing the report's own save depends on, and a charge taken off says what goes with it.
    await page.getByRole('button', { name: /^Modify/ }).click();
    await expect(page.getByText('You are editing')).toBeVisible();
    const list = page.getByRole('list', { name: 'Charges on this arrest' });
    await list.getByRole('button', { name: /^Remove/ }).click();
    await expect(list.getByText('A001, A002 go with this charge.')).toBeVisible();
    await list.getByRole('button', { name: /^Undo removal/ }).click();
    await list.getByRole('textbox', { name: 'Counts' }).fill('3');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    await page.getByRole('button', { name: /^Save/ }).first().click();
    await expect(page.getByText('Saved.')).toBeVisible();
    await page
      .getByRole('button', { name: /^Release/ })
      .first()
      .click();
    await expect(list.getByText('3 counts')).toBeVisible();
    await expect(numbers.getByText('A001, A002')).toBeVisible();
    noErrors();
  });

/** The clock on an agency wall that many hours ago ("2026-11-20T14:30"). */
const hoursAgo = (hours: number) =>
  new Date(Date.now() - hours * 3_600_000)
    .toLocaleString('sv-SE', { timeZone: 'America/Chicago', dateStyle: 'short', timeStyle: 'short' })
    .replace(' ', 'T');

for (const [width, height] of [
  [1280, 800],
  [390, 844],
] as const)
  test(`records custody on a closed arrest, past its limit until probable cause is found, at ${width} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    const noErrors = watchForErrors(page, [422]);
    await signInAsVisitor(page);
    const types = (await (await page.request.get('/api/v1/picklists/ArrestType')).json()) as {
      id: string;
      value: string;
    }[];
    // No charge yet counts as a misdemeanor: 24 hours to release, unless a magistrate finds probable cause.
    const arrest = await createArrest(page, {
      arrestedAt: `${hoursAgo(30)}:00`,
      arrestTypeId: types.find((t) => t.value === 'OnView')?.id,
    });
    const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
      headerName: string;
      requestToken: string;
    };
    for (const step of ['open', 'finalize', 'close']) {
      const done = await page.request.post(`/api/v1/arrests/${arrest.id}/${step}`, {
        headers: { [anti.headerName]: anti.requestToken },
      });
      expect(done.ok(), `${step}: ${await done.text()}`).toBe(true);
    }
    await page.goto(`/app/arrests/${arrest.id}`);
    await expect(page.getByText('This arrest is closed, so it can no longer be edited.')).toBeVisible();
    const custody = page.getByRole('region', { name: 'Custody' });
    const limits = custody.getByRole('list', { name: 'Time limits' });

    await custody.getByRole('button', { name: 'Edit the custody record' }).click();
    const where = custody.getByRole('button', { name: /Where the person went/ });
    await expect(where).toBeFocused();
    await page.keyboard.press('Enter');
    await page.getByRole('option', { name: 'Taken to jail' }).click();
    await custody.getByRole('button', { name: /Jail$/ }).click();
    await page.getByRole('option', { name: 'Collin County Jail' }).click();
    await fillDateTime(custody, 'Booked at', hoursAgo(40));
    await custody.getByRole('button', { name: 'Save the custody record' }).click();
    await expect(custody.getByRole('link', { name: /^Booked at: .*before the arrest/ })).toBeVisible();
    await fillDateTime(custody, 'Booked at', hoursAgo(28));
    await custody.getByRole('button', { name: 'Save the custody record' }).click();
    await expect(custody.getByText('The custody record is saved.')).toBeVisible();
    await expect(limits.getByText(/Past the limit: Release was due by/)).toBeVisible();
    await expect(limits.getByText(/^Due soon: Magistrate by .* left\)\.$/)).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

    await custody.getByRole('button', { name: 'Edit the custody record' }).click();
    await fillDateTime(custody, 'Seen by a magistrate', hoursAgo(4));
    await custody.getByRole('button', { name: 'Probable cause was found then too' }).click();
    await custody.getByRole('textbox', { name: 'Magistrate', exact: true }).fill('Hon. Linda Marsh');
    await page.keyboard.press('Enter');
    await expect(custody.getByText('The custody record is saved.')).toBeVisible();
    await expect(limits.getByRole('listitem')).toHaveCount(1);
    await expect(
      limits.getByText(/Probable cause was found, or the person released, .* after the limit\./),
    ).toBeVisible();
    // Another answer: what it does not ask is named before the save that clears it.
    await custody.getByRole('button', { name: 'Edit the custody record' }).click();
    await where.click();
    await page.getByRole('option', { name: 'Released without charges' }).click();
    await expect(custody.getByText(/^Saving clears what this answer does not ask for: Jail, Booked at/)).toBeVisible();
    await custody.getByRole('button', { name: 'Save the custody record' }).click();
    await expect(custody.getByText('Collin County Jail')).toHaveCount(0);
    await expect(limits).toHaveCount(0);
    noErrors();
  });

for (const [width, height] of [
  [1280, 800],
  [390, 844],
] as const)
  test(`records a juvenile's custody, from the processing office to the parent, at ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height });
    const noErrors = watchForErrors(page);
    await signInAsVisitor(page);
    const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
      headerName: string;
      requestToken: string;
    };
    const born = new Date(Date.now() - 15.5 * 365.25 * 86_400_000).toISOString().slice(0, 10);
    const createPerson = (reviewedMatchNameIds: string[] = []) =>
      page.request.post('/api/v1/names', {
        headers: { [anti.headerName]: anti.requestToken },
        data: {
          nameType: 'Person',
          lastOrBusinessName: `Younger${Date.now()}`,
          firstName: 'Riley',
          dateOfBirth: born,
          reviewedMatchNameIds,
          notDuplicateReason: 'A person made by the arrests e2e test.',
        },
      });
    let person = await createPerson();
    // The other width, or a retry, already made a Riley Younger born that day: say this is another person.
    if (person.status() === 409) {
      const { matches } = (await person.json()) as { matches: { candidate: { nameId: string } }[] };
      person = await createPerson(matches.map((m) => m.candidate.nameId));
    }
    expect(person.status(), await person.text()).toBe(201);
    const { name } = (await person.json()) as { name: { id: string } };
    const arrest = await createArrest(page, { nameId: name.id, arrestedAt: `${hoursAgo(5)}:00` });
    await page.goto(`/app/arrests/${arrest.id}`);
    const custody = page.getByRole('region', { name: 'Custody' });
    const limits = custody.getByRole('list', { name: 'Time limits' });

    // A juvenile's answers: no jail, and the office's hours run from the arrival there.
    await custody.getByRole('button', { name: 'Edit the custody record' }).click();
    await custody.getByRole('button', { name: /Where the person went/ }).click();
    await expect(page.getByRole('option', { name: 'Taken to school' })).toBeVisible();
    await expect(page.getByRole('option', { name: 'Taken to jail' })).toHaveCount(0);
    await page.getByRole('option', { name: 'At the juvenile processing office' }).click();
    await custody.getByRole('button', { name: /Juvenile processing office$/ }).click();
    await page.getByRole('option', { name: 'Demo PD Juvenile Office, Room 114' }).click();
    await fillDateTime(custody, 'Brought to the processing office', hoursAgo(4));
    await custody.getByRole('button', { name: 'Save the custody record' }).click();
    await expect(custody.getByText('The custody record is saved.')).toBeVisible();
    await expect(limits.getByText(/processing office by .* left\)/)).toBeVisible();
    await expect(limits.getByText(/Not told yet/)).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);

    // Released to the mother: that tells her, and both clocks end.
    await custody.getByRole('button', { name: 'Edit the custody record' }).click();
    await custody.getByRole('button', { name: /Where the person went/ }).click();
    await page.getByRole('option', { name: 'Released to a parent or other adult' }).click();
    await custody.getByRole('textbox', { name: 'Released to', exact: true }).fill('Morgan Younger');
    // Only a parent, a guardian or the adult they live with counts as told by it.
    await custody.getByRole('button', { name: /Who that is/ }).click();
    await page.getByRole('option', { name: 'Parent', exact: true }).click();
    await fillDateTime(custody, 'Released at', hoursAgo(1));
    await fillDateTime(custody, 'Left the processing office', hoursAgo(1));
    await custody.getByRole('button', { name: 'Save the custody record' }).click();
    await expect(custody.getByText('The custody record is saved.')).toBeVisible();
    await expect(custody.getByText('Morgan Younger')).toBeVisible();
    await expect(limits.getByText(/Not told yet/)).toHaveCount(0);
    noErrors();
  });

test('a new arrest from the keyboard: the arrestee, a charge, Create, and the record says so', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const charges = (await (await page.request.get('/api/v1/charges?q=theft&effectiveOn=2026-11-20')).json()) as {
    offenseName: string;
  }[];
  const charge = charges[0];
  expect(charge, 'a charge matching "theft"').toBeDefined();
  await page.goto('/app/arrests');
  await page.getByRole('link', { name: /^New arrest/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New arrest' })).toBeVisible();

  const arrestee = page.getByRole('combobox', { name: /^Arrestee/ });
  await arrestee.focus();
  await page.keyboard.type('Reyes');
  await page.getByRole('option', { name: /Reyes/ }).first().click();
  await expect(page.getByText(/Details are copied from the name record/)).toBeVisible();

  const chargeSearch = page.getByRole('combobox', { name: 'Add a charge' });
  await focusInView(chargeSearch);
  await page.keyboard.type(charge?.offenseName ?? '');
  await page
    .getByRole('option', { name: new RegExp((charge?.offenseName ?? '').replace(/[.*+?^${}()|[\]\\]/g, '\\$&')) })
    .first()
    .click();
  await expect(page.getByRole('list', { name: 'Charges the arrest will have' })).toContainText(
    charge?.offenseName ?? '',
  );

  await page.getByRole('button', { name: /Where the person went/ }).click();
  await page.getByRole('option', { name: 'Turned over to another agency' }).click();
  await page.getByRole('textbox', { name: 'Agency' }).fill('Allen Police Department');

  await page.getByRole('button', { name: /^Create the arrest/ }).click();
  await expect(page.getByText(/^Arrest #\d+ created\./)).toBeVisible();
  await expect(page.locator('[data-record-summary]')).toContainText('Reyes');
  await expect(page.getByRole('region', { name: 'Custody' }).getByText('Allen Police Department')).toBeVisible();
  const list = page.getByRole('list', { name: 'Charges on this arrest' });
  // By its line: a charge that may go on a citation has a tag beside its name.
  await expect(list.getByRole('listitem').filter({ hasText: charge?.offenseName ?? '' })).toBeVisible();
  noErrors();
});

test('a draft is opened from its record, another deleted and brought back with Undo', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const first = await createArrest(page);
  await page.goto(`/app/arrests/${first.id}`);
  await page.getByRole('button', { name: 'Open', exact: true }).click();
  await expect(page.getByText('Its status changes from Draft to Open.')).toBeVisible();
  await page.getByRole('button', { name: 'Open the arrest' }).click();
  await expect(page.getByText('Arrest opened.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Finalize' })).toBeVisible();

  const second = await createArrest(page);
  await page.goto(`/app/arrests/${second.id}`);
  await page.getByRole('button', { name: 'Delete', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  const notice = page.getByText(`Arrest #${second.recordNumber} deleted.`);
  await expect(notice).toBeVisible();
  // The notice takes focus, so a screen reader reads it, and keeps it once the page heading has had its turn.
  const noticeBox = notice.locator('xpath=ancestor::div[@tabindex="-1"][1]');
  await expect(noticeBox).toBeFocused();
  await page.waitForTimeout(300);
  await expect(noticeBox).toBeFocused();
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(page).toHaveURL(new RegExp(`/app/arrests/${second.id}$`));
  await expect(page.getByRole('button', { name: 'Delete', exact: true })).toBeVisible();
  noErrors();
});

test("a narrative is added to the arrest in Modify, edited under the narrative's own lock, and deleted", async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  await page.goto(`/app/arrests/${arrest.id}`);
  const section = page.getByRole('region', { name: 'Narratives' });
  await expect(section.getByText(/No narratives on this arrest yet\. Press Modify to add one\./)).toBeVisible();
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const add = section.getByRole('form', { name: 'Add a narrative' });
  await add.getByRole('textbox', { name: /^Title/ }).fill('Arrest narrative');
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('Taken into custody without incident.');
  await add.getByRole('button', { name: /Add narrative/ }).click();
  await expect(section.getByText('Narrative “Arrest narrative” added.')).toBeVisible();
  const item = section.getByRole('article', { name: 'Arrest narrative' });
  await expect(item).toContainText('without incident');

  await item.getByRole('button', { name: /Edit/ }).click();
  const editor = section.getByRole('form', { name: /Edit the narrative/ });
  await editor.getByRole('textbox', { name: /^Narrative/ }).fill('Taken into custody without incident or injury.');
  await editor.getByRole('button', { name: /^Save$/ }).click();
  await expect(section.getByRole('article', { name: 'Arrest narrative' })).toContainText('or injury');

  await section
    .getByRole('article', { name: 'Arrest narrative' })
    .getByRole('button', { name: /Delete/ })
    .click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete narrative' }).click();
  await expect(section.getByText(/No narratives on this arrest yet\./)).toBeVisible();
  noErrors();
});

test('a person not in the name index is created from the new-arrest form, searched first, and becomes the arrestee', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/arrests/new');
  await expect(page.getByRole('heading', { level: 1, name: 'New arrest' })).toBeVisible();
  // Letters only, so the search never holds the term back as an identifier.
  const last = `Arrestee${`${Date.now()}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;
  const arrestee = page.getByRole('combobox', { name: /^Arrestee/ });
  await arrestee.focus();
  await page.keyboard.type(`${last}, Pat`);
  // The list says no one matches; Escape closes it (the rest of the page is hidden from assistive tech while it is open).
  await expect(page.getByRole('option', { name: /No/ })).toBeVisible();
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: 'New name…' }).click();
  const dialog = page.getByRole('dialog', { name: 'New name' });
  await expect(dialog.getByRole('textbox', { name: /^Last name/ })).toHaveValue(last);
  await expect(dialog.getByRole('textbox', { name: 'First name' })).toHaveValue('Pat');
  await dialog.getByRole('button', { name: 'Find or create the name' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText(new RegExp(`${last}, Pat`)).first()).toBeVisible();
  await expect(page.getByText(/Details are copied from the name record/)).toBeVisible();
  noErrors();
});

/** A one-pixel PNG: the smallest photo the server takes. */
const png = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64',
);

test("what only the classic page had (B11): the arrestee's details copied again, a photo, and the NIBRS section", async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  await page.goto(`/app/arrests/${arrest.id}`);
  const nibrs = page.getByRole('region', { name: 'NIBRS' });
  await expect(nibrs.getByText(/Not reported yet|Reported|Not reported to NIBRS/).first()).toBeVisible();
  await expect(nibrs.getByRole('button', { name: 'Edit NIBRS fields' })).toHaveCount(0);
  const photos = page.getByRole('region', { name: 'Photos' });
  await expect(photos.getByText('No photos on this record.')).toBeVisible();

  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();
  await expect(nibrs.getByRole('button', { name: 'Edit NIBRS fields' })).toBeVisible();

  // A photo, saved at once under the lock.
  await photos.getByRole('button', { name: 'Add a photo' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add a photo' });
  await expect(dialog.getByText('The first photo on an arrest is its primary photo.')).toBeVisible();
  await dialog.locator('input[type="file"]').setInputFiles({ name: 'front.png', mimeType: 'image/png', buffer: png });
  await dialog.getByRole('button', { name: 'Add the photo' }).click();
  await expect(photos.getByText('Photo added as the primary photo.')).toBeVisible();

  // The arrest's own details changed, then copied again from the name record, which never had the change.
  const pob = page.getByRole('textbox', { name: 'Place of birth' });
  await pob.fill('Nowhere Junction');
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(pob).toHaveValue('Nowhere Junction');
  await page.getByRole('button', { name: 'Copy from the name record' }).click();
  await expect(page.getByText(/copied again from the name record when you save/)).toBeVisible();
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(pob).not.toHaveValue('Nowhere Junction');

  // Read back: the photo shows large, and nothing is offered outside Modify.
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await page.reload();
  await expect(photos.getByRole('img', { name: /^Mugshot of .*\(front\.png\)$/ })).toBeVisible();
  await expect(photos.getByRole('button')).toHaveCount(0);
  noErrors();
});

test('a probable cause affidavit is written, printed, signed on paper and marked as sworn, and its text is locked', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const arrest = await createArrest(page);
  await page.goto(`/app/arrests/${arrest.id}`);
  const section = page.getByRole('region', { name: 'Probable cause affidavit' });

  // One press opens the statement: nothing else is asked first, and the arrest is not locked for it.
  await section.getByRole('button', { name: 'Write the affidavit' }).click();
  const statement = section.getByRole('textbox', { name: 'Statement' });
  await expect(statement).toBeFocused();
  await statement.fill('I saw the person leave the store with the drill still in its box.');
  await section.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(section.getByText('I saw the person leave the store')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();

  const affiant = section.getByRole('checkbox', { name: /^I am the affiant/ });
  if (await affiant.isVisible()) await affiant.check();
  await expect(section.getByText('Check before printing')).toBeVisible();
  await expect(section.getByRole('button', { name: 'Mark as sworn' })).toHaveCount(0);
  const printed = page.waitForEvent('download');
  await section.getByRole('button', { name: 'Print to sign' }).click();
  const signed = await readFile(await (await printed).path());
  expect(signed.subarray(0, 4).toString()).toBe('%PDF');

  await section.getByRole('button', { name: 'Mark as sworn' }).click();
  const dialog = page.getByRole('dialog', { name: 'Mark affidavit 1 as sworn' });
  // Just now: a paper is not sworn to before it was printed.
  const swornAt = hoursAgo(0);
  await fillDateTime(dialog, 'Sworn on', swornAt);
  await dialog.getByRole('textbox', { name: /^Sworn before/ }).fill('Mara Whitfield');
  await dialog.getByRole('button', { name: /Their title/ }).click();
  await page.getByRole('option', { name: 'Magistrate', exact: true }).click();
  await dialog.getByRole('button', { name: 'Mark as sworn' }).click();
  await expect(dialog).toBeHidden();
  await expect(section.getByText('Mara Whitfield, Magistrate')).toBeVisible();
  await expect(section.getByRole('button', { name: 'Edit the statement' })).toHaveCount(0);

  // Read back after a reload: what is opened is the paper that was signed.
  await page.reload();
  await expect(section.getByText(new RegExp(`^\\w+ \\d+, \\d+, ${swornAt.slice(11)} C[SD]T$`))).toBeVisible();
  const kept = page.waitForEvent('download');
  await section.getByRole('button', { name: 'Open the print that was signed' }).click();
  expect((await readFile(await (await kept).path())).equals(signed)).toBe(true);
  noErrors();
});
