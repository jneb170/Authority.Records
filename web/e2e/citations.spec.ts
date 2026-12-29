import type { Page } from '@playwright/test';
import { expect, test } from './test';
import {
  attachDiagnostics,
  createIncident,
  fillDateTime,
  focusInView,
  signInAsVisitor,
  waitUntilSearchable,
  watchForErrors,
} from './helpers';

/** Every request URL the page makes, to show typed text never reaches an address. */
function recordUrls(page: Page): string[] {
  const urls: string[] = [];
  page.on('request', (r) => urls.push(r.url()));
  return urls;
}

test('the description search stays out of every URL, and Back restores it with the sort', async ({ page }) => {
  const noErrors = watchForErrors(page);
  const urls = recordUrls(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations');
  await expect(page.getByRole('heading', { level: 1, name: 'Citations' })).toBeVisible();

  // A seeded citation's description (DemoDataset.cs, "bennett-mip").
  const description = page.getByRole('searchbox', { name: 'Description contains' });
  await description.fill('Lantern Hill');
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toContainText('Lantern Hill');
  await expect(rows).toHaveCount(1);
  await expect(page).not.toHaveURL(/Lantern Hill/i);

  const issueDate = page.getByRole('columnheader', { name: /Issue date/ });
  await issueDate.click();
  await expect(page).toHaveURL(/sort=issuedate/);
  await expect(issueDate).toHaveAttribute('aria-sort', /ascending|descending/);

  await page.goBack();
  await expect(page).not.toHaveURL(/sort=issuedate/);
  await expect(description).toHaveValue('Lantern Hill');
  await expect(rows).toHaveCount(1);

  // Back once more is the list before the search: the box empties and every citation is listed again.
  await page.goBack();
  await expect(description).toHaveValue('');
  await expect(rows.nth(1)).toBeVisible();
  // Forward restores the search, and Clear removes it.
  await page.goForward();
  await expect(description).toHaveValue('Lantern Hill');
  await expect(rows).toHaveCount(1);

  await page.getByRole('button', { name: 'Clear' }).click();
  await expect(description).toHaveValue('');
  await expect(rows.nth(1)).toBeVisible();
  expect(urls.filter((u) => /haggard/i.test(u))).toEqual([]);
  noErrors();
});

test('a record by its number: the sections, the issue checklist and the way back to the list', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const answer = await page.request.get('/api/v1/citations/by-number/10000');
  expect(answer.status()).toBe(200);
  const { id } = (await answer.json()) as { id: string };

  await page.goto('/app/citations/by-number/10000');
  await expect(page).toHaveURL(new RegExp(`/app/citations/${id}$`));
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/Citation/);
  for (const section of [
    'Citation',
    'Defendant at the time of the citation',
    'Vehicle',
    'Violation',
    'Court appearance',
    'NIBRS',
  ])
    await expect(page.getByRole('region', { name: section, exact: true })).toBeVisible();
  // The checklist is the server's: a pending citation lists what it needs or says it is ready; an issued one says
  // nothing unless it lacks an element.
  const check = (await (await page.request.get(`/api/v1/citations/${id}/issue-check`)).json()) as {
    problems: { message: string }[];
  };
  const citation = (await (await page.request.get(`/api/v1/citations/${id}`)).json()) as { isIssued: boolean };
  if (!citation.isIssued && check.problems.length === 0) await expect(page.getByText('Ready to issue.')).toBeVisible();
  for (const p of check.problems) await expect(page.getByText(p.message, { exact: true })).toBeVisible();

  // The demo agency is in Texas: Print links the server's PDF itself, in a new tab (classic retirement B6a).
  await expect(page.getByRole('link', { name: /Print citation \(letter\)/ })).toHaveAttribute(
    'href',
    '/citations/10000/texas-pdf?size=letter',
  );
  // The classic page went in B6b: no way back to it.
  await expect(page.getByRole('link', { name: 'Open in the classic view' })).toHaveCount(0);
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Citations' }).click();
  await expect(page).toHaveURL(/\/app\/citations$/);
  noErrors();
});

test('an unknown citation number is "Citation not found"', async ({ page }) => {
  const noErrors = watchForErrors(page, [404]);
  await signInAsVisitor(page);
  await page.goto('/app/citations/by-number/999999');
  await expect(page.getByRole('heading', { level: 1, name: 'Citation not found' })).toBeVisible();
  noErrors();
});

/** A word no other citation's description has, so the list search finds this test's citation and only it. */
const uniqueWord = (prefix: string) =>
  `${prefix}${`${Date.now()}${Math.floor(Math.random() * 1000)}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;

test('a new citation in one press, then its own details changed under the lock and read back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations');
  await page.getByRole('link', { name: /New citation/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New citation' })).toBeVisible();

  const word = uniqueWord('citnew');
  await page.getByRole('textbox', { name: 'Description' }).fill(`E2E citation ${word}`);
  // A defendant is asked for (the visitor can search names); Create alone is refused.
  const defendant = page.getByRole('combobox', { name: 'Defendant' });
  await defendant.focus();
  await page.keyboard.type('Reyes');
  await page.getByRole('option', { name: /Reyes/ }).first().click();
  await page.getByRole('button', { name: /^Create the citation/ }).click();
  await expect(page.getByText(/Citation #\d+ created\./)).toBeVisible();
  await expect(page).toHaveURL(/\/app\/citations\/[0-9a-f-]{36}$/);
  await expect(page.getByText(`E2E citation ${word}`)).toBeVisible();

  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  const description = page.getByRole('textbox', { name: 'Description' });
  await description.fill(`E2E citation ${word} corrected`);
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  // Save releases the lock: Modify is back without a Release.
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();

  await page.reload();
  await expect(page.getByText(`E2E citation ${word} corrected`)).toBeVisible();
  noErrors();
});

test('an issued citation is corrected only through its own step, after the warning', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const issued = (await (await page.request.get('/api/v1/citations?IsIssued=true&PageSize=20')).json()) as {
    items: { id: string; isLocked: boolean }[];
  };
  // The demo seeds issued citations (DemoDataset.Citations.cs); one free of a lock is needed to correct.
  const free = issued.items.find((c) => !c.isLocked);
  expect(free, 'an issued citation nobody holds').toBeDefined();
  await page.goto(`/app/citations/${free?.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/Citation/);
  await expect(page.getByRole('button', { name: /^Modify/ })).toHaveCount(0);

  await page.getByRole('button', { name: /Correct issued citation…/ }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Correct this issued citation?' });
  await expect(dialog).toContainText('a change here does not change it');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByText(/You are editing/)).toHaveCount(0);

  await page.getByRole('button', { name: /Correct issued citation…/ }).click();
  await dialog.getByRole('button', { name: 'Continue' }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await expect(page.getByText('Correcting an issued citation')).toBeVisible();
  // Nothing changed: Release lets go without asking, and the demo's citation stays as it was.
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByRole('button', { name: /Correct issued citation…/ })).toBeVisible();
  noErrors();
});

test('the defendant snapshot: edited as the citation’s own record, its SSN masked, kept and replaced', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations/new');
  await expect(page.getByRole('heading', { level: 1, name: 'New citation' })).toBeVisible();
  const word = uniqueWord('citdef');
  await page.getByRole('textbox', { name: 'Description' }).fill(`E2E defendant ${word}`);
  await page.getByRole('combobox', { name: 'Defendant' }).focus();
  await page.keyboard.type('Reyes');
  await page.getByRole('option', { name: /Reyes/ }).first().click();
  await page.getByRole('button', { name: /^Create the citation/ }).click();
  await expect(page.getByText(/Citation #\d+ created\./)).toBeVisible();
  const defendant = page.getByRole('region', { name: 'Defendant at the time of the citation' });

  // An SSN entered: typed in full, then only ever shown masked.
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await defendant.getByRole('textbox', { name: 'SSN' }).fill('521-43-6789');
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  await expect(defendant).toContainText('***-**-6789');
  await expect(page.getByText('521-43-6789')).toHaveCount(0);

  // Another field of the snapshot changed: the mask goes back with the same defendant and the stored number is kept.
  const middle = `Q${word.slice(-4)}`;
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await expect(defendant.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-6789');
  await defendant.getByRole('textbox', { name: 'Middle name' }).fill(middle);
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  await expect(defendant).toContainText(middle);
  await expect(defendant).toContainText('***-**-6789');

  // Replaced on the user's word.
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await defendant.getByRole('button', { name: 'Replace SSN' }).click();
  await defendant.getByRole('textbox', { name: 'SSN' }).fill('521-43-6790');
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  await expect(defendant).toContainText('***-**-6790');

  // Copied again from the name record: the citation's own changes go, the name record never had them.
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await defendant.getByRole('button', { name: 'Copy from the name record' }).click();
  await expect(defendant.getByText(/copied again from the name record when you save/)).toBeVisible();
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await expect(defendant).not.toContainText(middle);
  noErrors();
});

test('the vehicle, violation, flags, court appearance and officer: edited under the lock and read back', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations/new');
  const word = uniqueWord('citparts');
  await page.getByRole('textbox', { name: 'Description' }).fill(`E2E citation ${word}`);
  const defendant = page.getByRole('combobox', { name: 'Defendant' });
  await defendant.focus();
  await page.keyboard.type('Reyes');
  await page.getByRole('option', { name: /Reyes/ }).first().click();
  await page.getByRole('button', { name: /^Create the citation/ }).click();
  await expect(page.getByText(/Citation #\d+ created\./)).toBeVisible();

  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await page.getByRole('textbox', { name: 'Plate number' }).fill(`P${word.slice(-6).toUpperCase()}`);
  await page.getByRole('textbox', { name: 'Make' }).fill('Ford');
  await page.getByRole('textbox', { name: 'Speed (mph)' }).fill('52');
  await page.getByRole('textbox', { name: 'Zone (mph)' }).fill('35');
  // The flags come from the server's catalogue, by their labels and in its sections.
  const flagName = 'Unable to stop in assured clear distance ahead';
  // A React Aria checkbox: Space on the box, as from the keyboard.
  const flag = page.getByRole('checkbox', { name: flagName });
  await flag.focus();
  await page.keyboard.press('Space');
  await expect(flag).toBeChecked();
  await fillDateTime(page, 'Court appearance date and time', '2027-03-04T0930');
  await page.getByRole('textbox', { name: 'Officer name' }).fill(`Ofc. ${word}`);
  await page.getByRole('textbox', { name: 'Badge or ID' }).fill('412');
  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();

  await page.reload();
  const vehicle = page.getByRole('region', { name: 'Vehicle', exact: true });
  await expect(vehicle).toContainText(`P${word.slice(-6).toUpperCase()}`);
  await expect(vehicle).toContainText('Ford');
  const violation = page.getByRole('region', { name: 'Violation' });
  await expect(violation).toContainText('52 mph');
  await expect(violation).toContainText(flagName);
  await expect(page.getByRole('region', { name: 'Court appearance' })).toContainText('Mar 4, 2027');
  await expect(page.getByRole('region', { name: 'Officer or complainant' })).toContainText(`Ofc. ${word}`);
  noErrors();
});

/** A pending citation of the test's own, with a defendant, by the API (the demo seeds issued citations only). */
async function createCitation(page: Page): Promise<{ id: string; recordNumber: number }> {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const names = (await (await page.request.get('/api/v1/names?NameType=Person&PageSize=1')).json()) as {
    items: { id: string }[];
  };
  const response = await page.request.post('/api/v1/citations', {
    headers: { [anti.headerName]: anti.requestToken },
    data: {
      defendantNameId: names.items[0]?.id,
      issueDate: '2026-11-20T14:30:00',
      issueTimeUnknown: false,
      entryTimeZoneId: 'America/Chicago',
      description: `E2E citation ${uniqueWord('citlinks')}`,
    },
  });
  expect(response.status(), await response.text()).toBe(201);
  return (await response.json()) as { id: string; recordNumber: number };
}

test('adds a charge and links an incident in Modify, saved together and read back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const citation = await createCitation(page);
  const incident = await createIncident(page, 'citlink', 'Citation link e2e');
  // Taken from the API, so the test does not depend on which charges were seeded: any citation-eligible one in effect
  // on the issue date (a one-letter term, since the route needs one).
  const charges = (await (
    await page.request.get('/api/v1/charges?q=a&effectiveOn=2026-11-20&citationEligibleOnly=true')
  ).json()) as { id: string; offenseName: string }[];
  const charge = charges[0];
  expect(charge, 'a citation-eligible charge in effect on the issue date').toBeDefined();

  await page.goto(`/app/citations/${citation.id}`);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();

  const chargeSearch = page.getByRole('combobox', { name: 'Add a charge' });
  await focusInView(chargeSearch);
  // A citation takes fine-only charges: a higher value has none here, and the charge that is listed says so.
  await page.keyboard.type('theft 450');
  await expect(page.getByRole('option').first()).toContainText('Not for a value of $450');
  await chargeSearch.press('ControlOrMeta+a');
  await page.keyboard.type(charge?.offenseName ?? '');
  await page
    .getByRole('option', { name: new RegExp((charge?.offenseName ?? '').replace(/[.*+?^${}()|[\]\\]/g, '\\$&')) })
    .first()
    .click();
  await expect(page.getByText('To be added on save')).toBeVisible();

  // Focus, then type as a user does: fill() can scroll the page, and React Aria closes a popover when it scrolls.
  const incidentSearch = page.getByRole('combobox', { name: 'Link an incident' });
  await focusInView(incidentSearch);
  const option = page.getByRole('option').filter({ hasText: `ID ${incident.recordNumber}` });
  try {
    await waitUntilSearchable(page, incident);
    await page.keyboard.type(incident.token);
    await expect(option).toBeVisible();
  } catch (e) {
    await attachDiagnostics(page, { 'POST /incidents (the test incident)': incident.createAnswer });
    throw e;
  }
  await option.click();
  await expect(page.getByText('To be linked on save')).toBeVisible();

  await page.getByRole('button', { name: /^Save/ }).first().click();
  await expect(page.getByText('Saved.')).toBeVisible();
  await page.reload();
  const chargeList = page.getByRole('list', { name: 'Charges on this citation' });
  await expect(chargeList.getByText(charge?.offenseName ?? '', { exact: true })).toBeVisible();
  const incidentList = page.getByRole('list', { name: 'Incidents this citation is linked to' });
  await expect(incidentList.getByRole('link', { name: incident.label })).toBeVisible();
  noErrors();
});

/** The antiforgery header every unsafe request carries. */
async function antiforgery(page: Page): Promise<Record<string, string>> {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [anti.headerName]: anti.requestToken };
}

/**
 * Gives the citation every element the law and the agency's default settings require, by the API under the citation's
 * own lock (what the screens would type, without the test depending on each field's control): a court and a violation
 * source from the agency's picklists, a seeded location, the defendant's address, the officer and the appearance.
 */
async function completeForIssue(page: Page, id: string) {
  const headers = await antiforgery(page);
  const first = async (type: string) => {
    const items = (await (await page.request.get(`/api/v1/picklists/${type}`)).json()) as { id: string }[];
    expect(items[0], `a ${type} picklist item`).toBeDefined();
    return items[0]?.id;
  };
  const court = await first('Court');
  const source = await first('ViolationSourceType');
  const locations = (await (await page.request.get('/api/v1/locations?Page=1&PageSize=1')).json()) as {
    items: { id: string; recordNumber: number }[];
  };
  const location = locations.items[0];
  expect(location, 'a seeded location').toBeDefined();
  const current = (await (await page.request.get(`/api/v1/citations/${id}`)).json()) as {
    version: string;
    citationNum: string | null;
    defendantNameId: string | null;
  };
  expect((await page.request.post(`/api/v1/citations/${id}/lock`, { headers })).ok()).toBe(true);
  const saved = await page.request.put(`/api/v1/citations/${id}`, {
    headers,
    data: {
      expectedVersion: current.version,
      citationNum: current.citationNum,
      defendantNameId: current.defendantNameId,
      description: 'Speeding, 45 in a 30',
      issueDate: '2026-11-20T14:30:00',
      issueTimeUnknown: false,
      entryTimeZoneId: 'America/Chicago',
      courtId: court,
      locationId: location?.id,
      atTimeOfName: {
        nameType: 'Person',
        lastOrBusinessName: 'Okafor',
        firstName: 'Ada',
        isCitizen: false,
        isUnidentified: false,
        primaryAddress: {
          locationId: location?.id,
          locationRecordNumber: location?.recordNumber,
          address: '1 Main St',
        },
      },
      officerProfile: { officerName: 'Ofc. Diaz', badgeOrIdentifier: '4471' },
      offenseDetails: {
        violationSourceTypeId: source,
        violationSection: 'TRC 545.351',
        courtAppearanceDateTime: '2026-12-15T09:00:00',
        courtAppearanceLocationId: location?.id,
      },
    },
  });
  expect(saved.ok(), await saved.text()).toBe(true);
  expect((await page.request.delete(`/api/v1/citations/${id}/lock`, { headers })).ok()).toBe(true);
}

test('Issue is refused with the checklist, then issued once the citation is complete', async ({ page }) => {
  const noErrors = watchForErrors(page, [422]);
  await signInAsVisitor(page);
  const citation = await createCitation(page);
  await page.goto(`/app/citations/${citation.id}`);
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();

  // Not complete: the confirmation lists what the check says, and the server refuses.
  await page.getByRole('button', { name: 'Issue…' }).click();
  const ask = page.getByRole('alertdialog', { name: /^Issue citation/ });
  await expect(ask.getByText(/The latest check says it still lacks/)).toBeVisible();
  await ask.getByRole('button', { name: 'Issue' }).click();
  const checklist = page.getByRole('region', { name: 'Issue checklist' });
  await expect(checklist.getByText('The citation was not issued')).toBeVisible();
  await expect(checklist).toBeFocused();
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();

  await completeForIssue(page, citation.id);
  await page.reload();
  await expect(page.getByText('Ready to issue.')).toBeVisible();
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText(/You are editing/)).toBeVisible();
  await page.getByRole('button', { name: 'Issue…' }).click();
  const again = page.getByRole('alertdialog', { name: /^Issue citation/ });
  await expect(again.getByText(/cannot be set back to pending/)).toBeVisible();
  await expect(again.getByText(/still lacks/)).toHaveCount(0);
  await again.getByRole('button', { name: 'Issue' }).click();
  await expect(page.getByText('Issued.', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: /Correct issued citation/ })).toBeVisible();
  await page.reload();
  await expect(page.getByRole('button', { name: /Correct issued citation/ })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Delete…' })).toHaveCount(0);
  noErrors();
});

test('a pending citation is deleted from its record, and Undo on the list brings it back', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const citation = await createCitation(page);
  await page.goto(`/app/citations/${citation.id}`);
  await page.getByRole('button', { name: 'Delete…' }).click();
  await page
    .getByRole('alertdialog', { name: 'Delete this pending citation?' })
    .getByRole('button', { name: 'Delete' })
    .click();
  await expect(page).toHaveURL(/\/app\/citations$/);
  await expect(page.getByText(`Citation #${citation.recordNumber} deleted.`)).toBeVisible();
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(page).toHaveURL(new RegExp(`/app/citations/${citation.id}$`));
  await expect(page.getByRole('button', { name: 'Delete…' })).toBeVisible();
  noErrors();
});

test("a narrative is added to the citation in Modify, edited under the narrative's own lock, and deleted", async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const citation = await createCitation(page);
  await page.goto(`/app/citations/${citation.id}`);
  const section = page.getByRole('region', { name: 'Narratives' });
  await expect(section.getByText(/No narratives on this citation yet\. Press Modify to add one\./)).toBeVisible();
  await page.getByRole('button', { name: /^Modify/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const add = section.getByRole('form', { name: 'Add a narrative' });
  await add.getByRole('textbox', { name: /^Title/ }).fill('Stop narrative');
  await add.getByRole('textbox', { name: /^Narrative/ }).fill('Stopped on the frontage road.');
  await add.getByRole('button', { name: /Add narrative/ }).click();
  await expect(section.getByText('Narrative “Stop narrative” added.')).toBeVisible();
  const item = section.getByRole('article', { name: 'Stop narrative' });
  await expect(item).toContainText('frontage road');

  await item.getByRole('button', { name: /Edit/ }).click();
  const editor = section.getByRole('form', { name: /Edit the narrative/ });
  await editor.getByRole('textbox', { name: /^Narrative/ }).fill('Stopped on the frontage road at night.');
  await editor.getByRole('button', { name: /^Save$/ }).click();
  await expect(section.getByRole('article', { name: 'Stop narrative' })).toContainText('at night');

  await section
    .getByRole('article', { name: 'Stop narrative' })
    .getByRole('button', { name: /Delete/ })
    .click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete narrative' }).click();
  await expect(section.getByText(/No narratives on this citation yet\./)).toBeVisible();
  noErrors();
});

test('a scanned licence checks the name index before it offers a new defendant', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/citations/new');
  await page.getByRole('button', { name: /Scan licence/ }).click();
  const box = page.getByRole('textbox', { name: /Scanned barcode/ });
  await expect(box).toBeFocused();

  // An invented Texas licence (no real person), with a number and a last name of the test's own.
  const lf = '\n';
  const number = String(Math.floor(10_000_000 + Math.random() * 89_999_999));
  const last = `ZYL${Date.now().toString(36).toUpperCase()}`;
  await box.fill(
    `@${lf}\u001e\rANSI 636015100001DL00310240DLDAQ${number}${lf}DCS${last}${lf}DACJOHN${lf}DADQUINCY${lf}` +
      `DBB01311990${lf}DBA04152030${lf}DBD04152022${lf}DBC1${lf}DAYBRO${lf}DAZBLK${lf}DAU070 IN${lf}` +
      `DAG123 MAIN ST${lf}DAIAUSTIN${lf}DAJTX${lf}DAK787011234  ${lf}DCGUSA${lf}DDEN${lf}DDFN${lf}DDGN\r`,
  );
  await page.getByRole('button', { name: 'Read scan' }).click();
  await expect(box).toHaveValue('');
  await page.getByRole('button', { name: 'Add this person…' }).click();
  const dialog = page.getByRole('dialog', { name: 'New name' });
  await expect(dialog.getByRole('textbox', { name: /Last name/ })).toHaveValue(new RegExp(last, 'i'));
  await expect(dialog).toContainText(number);
  await dialog.getByRole('button', { name: 'Find or create the name' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole('button', { name: new RegExp(`^Remove ${last}`, 'i') })).toBeVisible();

  // The same card again finds the person just added.
  await page.getByRole('button', { name: /Scan licence/ }).click();
  await page
    .getByRole('textbox', { name: /Scanned barcode/ })
    .fill(
      `@${lf}\u001e\rANSI 636015100001DL00310240DLDAQ${number}${lf}DCS${last}${lf}DACJOHN${lf}DBB01311990${lf}DAJTX\r`,
    );
  await page.getByRole('button', { name: 'Read scan' }).click();
  await expect(page.getByRole('button', { name: new RegExp(`^Choose ${last}`, 'i') })).toBeVisible();
  noErrors();
});
