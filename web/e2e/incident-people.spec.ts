// The People section of the incident screen (spec web-incidents, PR 5b) against the real host: a person from the name
// index put on the test's own report in a role, their row saved and read back, then taken off, all from the keyboard
// where a user would use it; and on an approved report, only in an amendment (1.1 PR 3c). Each report is the test's
// own, so no other test meets it, and a seeded approved report is never sent back for approval by this one.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { pressModify, signInAsVisitor, watchForErrors, openPart } from './helpers';

async function send(page: Page, method: 'post' | 'put' | 'delete', url: string, data?: object) {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const response = await page.request[method](url, { headers: { [anti.headerName]: anti.requestToken }, data });
  expect(response.ok(), `${method.toUpperCase()} ${url}: ${response.status()} ${await response.text()}`).toBe(true);
  return response;
}

async function createIncident(page: Page): Promise<string> {
  const created = await send(page, 'post', '/api/v1/incidents', { description: `People e2e ${Date.now()}` });
  return ((await created.json()) as { id: string }).id;
}

/** A report of the test's own with what approval needs (when, where, a narrative), approved by its author. */
async function createApprovedReport(page: Page): Promise<string> {
  const created = (await (
    await send(page, 'post', '/api/v1/incidents', { description: `People amendment e2e ${Date.now()}` })
  ).json()) as { id: string; version: string; details: { incidentNum: string } };
  const location = (await (
    await send(page, 'post', '/api/v1/locations', { streetAddress: `${Date.now()} People Way`, city: 'Plano' })
  ).json()) as { id: string };
  await send(page, 'post', `/api/v1/incidents/${created.id}/lock`);
  await send(page, 'put', `/api/v1/incidents/${created.id}`, {
    incidentNum: created.details.incidentNum,
    expectedVersion: created.version,
    description: 'A neighbour dispute, reported by a witness.',
    locationId: location.id,
    occurredOn: new Date(Date.now() - 60 * 60 * 1000).toISOString(),
  });
  await send(page, 'post', `/api/v1/incidents/${created.id}/narratives`, {
    title: 'Initial',
    content: 'Officer arrived.',
  });
  await send(page, 'delete', `/api/v1/incidents/${created.id}/lock`);
  await send(page, 'post', `/api/v1/incidents/${created.id}/review/submit`, { approveNow: true });
  return created.id;
}

/** Chooses the first "Reyes" the name index offers and the first role; answers the name chosen and the role. */
async function choosePersonAndRole(page: Page) {
  const people = page.getByRole('region', { name: 'People' });
  await people.getByRole('combobox', { name: /Person \(required\)/ }).focus();
  await page.keyboard.type('Reyes');
  const option = page.getByRole('option', { name: /Reyes/ }).first();
  const chosen = (((await option.textContent()) ?? '').split('·')[0] ?? '').trim();
  await option.click();
  await people.getByRole('button', { name: /Role/ }).click();
  const role = page.getByRole('option').first();
  const roleLabel = ((await role.textContent()) ?? '').trim();
  await role.click();
  return { chosen, roleLabel };
}

test('a person is added from the name index in a role, their row saved and read back, then taken off', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await createIncident(page);
  await page.goto(`/app/incidents/${id}`);
  const people = await openPart(page, 'People');
  await expect(people.getByText('No people are recorded on this report.')).toBeVisible();

  // Add: the name index search, then a role. No lock on the report is needed.
  await people.getByRole('button', { name: 'Add person' }).click();
  const search = people.getByRole('combobox', { name: /Person \(required\)/ });
  await expect(search).toBeFocused();
  await page.keyboard.type('Reyes');
  const option = page.getByRole('option', { name: /Reyes/ }).first();
  const chosen = (((await option.textContent()) ?? '').split('·')[0] ?? '').trim();
  await option.click();
  await expect(people.getByText(`Person: ${chosen}`)).toBeVisible();
  await people.getByRole('button', { name: /Role/ }).click();
  const role = page.getByRole('option').first();
  const roleLabel = ((await role.textContent()) ?? '').trim();
  await role.click();
  await people.getByRole('button', { name: 'Add to the report' }).click();

  const heading = people.getByRole('heading', { name: `${roleLabel} 1: ${chosen}` });
  await expect(people.getByText(`${chosen} added to the report as ${roleLabel} 1.`)).toBeVisible();
  await expect(heading).toBeFocused();

  // The row: statement taken and the description at the time, saved together.
  const description = `Grey jacket, fled on foot ${Date.now()}`;
  await people.getByRole('button', { name: `Edit ${roleLabel} 1: ${chosen}` }).click();
  await people.getByRole('button', { name: /Statement taken/ }).click();
  await page.getByRole('option', { name: 'Yes' }).click();
  await people.getByRole('textbox', { name: /Description and clothing/ }).fill(description);
  await people.getByRole('button', { name: 'Save' }).click();
  await expect(people.getByText(`${chosen} saved.`)).toBeVisible();
  await expect(heading).toBeFocused();

  // Read back from the server.
  await page.reload();
  // Each person is a list item named by its heading.
  const card = page.getByRole('listitem', { name: `${roleLabel} 1: ${chosen}` });
  // While the report is read a person is a short row (roadmap 4.13): opened, it holds the rest and what may be done.
  await card.getByRole('button', { name: `Open ${roleLabel} 1: ${chosen}` }).click();
  await expect(card.getByText(description)).toBeVisible();
  await expect(card).toContainText('Statement takenYes');

  // Off the report, after asking; the number is not reused.
  await card.getByRole('button', { name: `Remove ${roleLabel} 1: ${chosen}` }).click();
  const dialog = page.getByRole('alertdialog');
  await expect(dialog).toContainText('the number 1 is not reused');
  await dialog.getByRole('button', { name: 'Remove' }).click();
  await expect(page.getByText(`${roleLabel} 1 removed from the report.`)).toBeVisible();
  await expect(page.getByText('No people are recorded on this report.')).toBeVisible();
  noErrors();
});

test('someone not identified is added from Add person with how they looked, an estimated age and a description', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await createIncident(page);
  await page.goto(`/app/incidents/${id}`);
  // From the card of what is not on the report, which opens the part at its Add form.
  await page.getByRole('region', { name: 'Not on this report' }).getByRole('button', { name: 'Add person' }).click();
  const people = page.getByRole('region', { name: 'People' });
  // A React Aria checkbox: Space on the box, as from the keyboard.
  const notIdentified = people.getByRole('checkbox', { name: 'Not identified (an unknown person)' });
  await notIdentified.focus();
  await page.keyboard.press('Space');
  await expect(notIdentified).toBeChecked();
  // No name search: the person is described instead.
  await expect(people.getByRole('combobox', { name: /Person \(required\)/ })).toHaveCount(0);
  await people.getByRole('button', { name: /Role/ }).click();
  const role = page.getByRole('option').first();
  const roleLabel = ((await role.textContent()) ?? '').trim();
  await role.click();
  await people.getByRole('button', { name: /Sex$/ }).click();
  await page.getByRole('option', { name: 'Male', exact: true }).click();
  await people.getByRole('textbox', { name: 'Height' }).fill('510');
  await people.getByRole('textbox', { name: /Estimated age, from/ }).fill('20');
  await people.getByRole('textbox', { name: /Estimated age, to/ }).fill('30');
  const description = `Red hooded sweatshirt, fled north ${Date.now()}`;
  await people.getByRole('textbox', { name: /Description and clothing/ }).fill(description);
  await people.getByRole('button', { name: 'Add to the report' }).click();

  await expect(people.getByText(`Unidentified person added to the report as ${roleLabel} 1.`)).toBeVisible();
  const heading = people.getByRole('heading', { name: `${roleLabel} 1: Unknown` });
  await expect(heading).toBeFocused();

  // Read back from the server: the report's copy marked unidentified, the estimate and the description.
  await page.reload();
  const card = page.getByRole('listitem', { name: `${roleLabel} 1: Unknown` });
  await expect(card.getByText('Unidentified', { exact: true })).toBeVisible();
  await expect(card).toContainText('About 20 to 30');
  await expect(card).toContainText('Male');
  // The closed row says who; the description is in the opened row.
  await card.getByRole('button', { name: `Open ${roleLabel} 1: Unknown` }).click();
  await expect(card).toContainText(description);
  noErrors();
});

test('on an approved report a person is added only in an amendment, which Modify opens with a reason', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await createApprovedReport(page);
  await page.goto(`/app/incidents/${id}`);
  const people = await openPart(page, 'People');
  await expect(
    people.getByText(/This report is approved\. To change its people, press Modify and say why/),
  ).toBeVisible();
  await expect(people.getByRole('button', { name: 'Add person' })).toHaveCount(0);

  await pressModify(page, `Add the witness (${Date.now()}).`);
  await expect(page.getByText('You are editing')).toBeVisible();
  await people.getByRole('button', { name: 'Add person' }).click();
  const { chosen, roleLabel } = await choosePersonAndRole(page);
  await people.getByRole('button', { name: 'Add to the report' }).click();
  await expect(people.getByText(`${chosen} added to the report as ${roleLabel} 1.`)).toBeVisible();
  // The review lists the amendment the person was added in.
  await expect(
    page.getByRole('region', { name: /Supervisor review/ }).getByText(/^Amendments after approval/),
  ).toBeVisible();

  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByText('You are editing')).toHaveCount(0);
  await expect(people.getByRole('heading', { name: `${roleLabel} 1: ${chosen}` })).toBeVisible();
  // Released, the amendment ends. Where the agency sends an amended report back for approval it is changed as a
  // reopened one is; otherwise it is approved again and the card offers nothing until the next amendment.
  const { reviewStatus } = (await (await page.request.get(`/api/v1/incidents/${id}`)).json()) as {
    reviewStatus: string;
  };
  if (reviewStatus === 'Approved') {
    await expect(people.getByText(/press Modify and say why/)).toBeVisible();
    await expect(people.getByRole('button', { name: 'Add person' })).toHaveCount(0);
  } else {
    expect(reviewStatus).toBe('Amended');
    await expect(people.getByRole('button', { name: 'Add person' })).toBeVisible();
  }
  noErrors();
});
