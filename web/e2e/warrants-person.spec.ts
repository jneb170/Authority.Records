import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

// Where an officer meets the person (roadmap 1.16, D29, PR 6): the marker in the name list, the warrant section on the
// name profile, the line on the classic pages, and serving a warrant with a finalized arrest of the person. The seeded
// warrants are Modules.Records.UI/Demo/DemoWarrants.cs: Kevin Doyle's is active, armed and dangerous; Jason Kim's is
// sealed, which a visitor (a Supervisor, without warrant.confidential) sees only as a restricted notice (D21).

test('an officer searching a name sees the marker, and the profile shows the warrant with its cautions first', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/names');
  const search = page.getByRole('search', { name: 'Search names' });
  const rows = page.locator('[role="row"][data-href]');

  await search.getByRole('searchbox', { name: /Part of a name/ }).fill('Doyle');
  await search.getByRole('button', { name: 'Search', exact: true }).click();
  const doyle = rows.filter({ hasText: 'Kevin' }).first();
  await expect(doyle).toContainText('Active warrant');

  await doyle.click();
  const section = page.getByRole('region', { name: 'Warrants' });
  await expect(section.getByRole('heading', { name: 'Active warrant' })).toBeVisible();
  await expect(section).toContainText('Armed and dangerous (CMC 00)');
  await expect(section).toContainText('confirm before acting');
  await expect(section.getByRole('link', { name: /^Warrant #\d+$/ })).toBeVisible();

  // The classic name page's one line, linking back to the profile.
  await page.getByRole('link', { name: /Open in the classic view/ }).click();
  const line = page.getByRole('note', { name: 'Warrants' });
  await expect(line).toContainText("Active warrant in this agency's file.");
  await expect(line).toContainText('Caution: Armed and dangerous (CMC 00)');
  await expect(line.getByRole('link', { name: 'View the warrants' })).toHaveAttribute('href', /^\/app\/names\//);

  // A sealed warrant: the marker and the section say only that one is on file, with nothing that names it (D21).
  await page.goto('/app/names');
  await search.getByRole('searchbox', { name: /Part of a name/ }).fill('Kim');
  await search.getByRole('button', { name: 'Search', exact: true }).click();
  const kim = rows.filter({ hasText: 'Jason' }).first();
  await expect(kim).toContainText('Restricted warrant on file');
  await kim.click();
  const restricted = page.getByRole('region', { name: 'Warrants' });
  await expect(restricted.getByRole('heading', { name: 'Restricted warrant on file' })).toBeVisible();
  await expect(restricted).toContainText('contact the warrants unit');
  await expect(restricted.getByRole('link')).toHaveCount(0);
  noErrors();
});

test('an arrest of the person warns of the warrant, and once finalized serves it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { arrest, warrantRecordNumber, last } = await personWithWarrantAndArrest(page);

  // The new arrest form warns once the arrestee is chosen. In a page of its own, closed without its leave guard, since
  // the form holds what was chosen.
  const form = await page.context().newPage();
  await form.goto('/app/arrests/new');
  await form.getByRole('combobox', { name: /^Arrestee/ }).focus();
  await form.keyboard.type(last);
  await form
    .getByRole('option', { name: new RegExp(last, 'i') })
    .first()
    .click();
  const warning = form.getByRole('region', { name: 'Warrants on the arrestee' });
  await expect(warning.getByRole('heading', { name: 'Active warrant' })).toBeVisible();
  await expect(warning).toContainText('Armed and dangerous (CMC 00)');
  await expect(warning.getByRole('button', { name: /^Serve warrant/ })).toHaveCount(0);
  await form.close();

  // The classic arrest page's line, before anything is served.
  await page.goto(`/arrests/${arrest.recordNumber}`);
  await expect(page.getByRole('note', { name: 'Warrants' })).toContainText("Active warrant in this agency's file.");

  await page.goto(`/app/arrests/${arrest.id}`);
  const section = page.getByRole('region', { name: 'Warrants on the arrestee' });
  await expect(section.getByRole('heading', { name: 'Active warrant' })).toBeVisible();
  await expect(section).toContainText('Armed and dangerous (CMC 00)');

  await section.getByRole('button', { name: `Serve warrant #${warrantRecordNumber} with this arrest` }).click();
  const dialog = page.getByRole('dialog', { name: 'Record service' });
  await expect(dialog.getByRole('textbox', { name: /^Arrest #/ })).toHaveValue(String(arrest.recordNumber));
  await dialog.getByRole('button', { name: 'Record service' }).click();

  await expect(
    section.getByText(`Warrant #${warrantRecordNumber} is recorded as served by this arrest.`),
  ).toBeVisible();
  await expect(section.getByRole('heading', { name: 'Served by this arrest' })).toBeVisible();
  // The button that opened the dialog is gone: the card's heading has the focus once the dialog has given it back.
  await expect(section.getByRole('heading', { name: 'Warrants on the arrestee' })).toBeFocused();
  await expect(section.getByRole('link', { name: `Warrant #${warrantRecordNumber}` })).toBeVisible();
  await expect(section.getByRole('heading', { name: 'Active warrant' })).toHaveCount(0);
  // On screen, and said to a screen reader (a status line, visually hidden).
  await expect(section.getByText(/^No warrant shown from this agency's file/)).toHaveCount(2);
  await expect(
    section.getByRole('status').filter({ hasText: /^No warrant shown from this agency's file/ }),
  ).toHaveCount(1);
  noErrors();
});

/**
 * A person of the test's own with an active warrant (armed and dangerous) and a finalized arrest of them, all through
 * the API, so the test changes no seeded record another test reads.
 */
async function personWithWarrantAndArrest(page: Page) {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const headers = { [anti.headerName]: anti.requestToken };
  const post = async (path: string, data?: unknown) => {
    const response = await page.request.post(path, { headers, data });
    expect(response.ok(), `${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined : ((await response.json()) as Record<string, unknown>);
  };
  const iso = (daysAgo: number) => new Date(Date.now() - daysAgo * 86_400_000).toISOString().slice(0, 10);
  // Letters only, so no other name matches it and it never looks like an identifier.
  const last = `Servetest${`${Date.now()}`.replace(/\d/g, (d) => 'abcdefghij'[Number(d)] ?? 'z')}`;

  const created = (await post('/api/v1/names', {
    nameType: 'Person',
    lastOrBusinessName: last,
    firstName: 'Warren',
  })) as { name: { id: string } | null };
  const name = { id: created.name?.id ?? '' };
  expect(name.id, 'The new name is read back.').not.toBe('');
  const options = (await (await page.request.get('/api/v1/warrants/options')).json()) as {
    types: { id: string }[];
    cautions: { id: string; value: string }[];
  };
  const warrant = (await post('/api/v1/warrants', {
    details: {
      typeId: options.types[0]?.id,
      warrantNumber: `E2E-SERVE-${Date.now()}`,
      issuingCourtName: 'Plano Municipal Court',
      issuedOn: iso(3),
      receivedOn: iso(2),
      subjectNameId: name.id,
      subjectNameAsOnWarrant: `${last.toUpperCase()}, WARREN`,
      level: 'Misdemeanor',
      charges: [{ chargeId: null, offenseText: 'Failure to appear', counts: 1 }],
      extradition: 'Full',
      cautionIds: options.cautions.filter((c) => c.value === '00').map((c) => c.id),
    },
  })) as { id: string; recordNumber: number };
  // Yesterday at midday on the agency's clock: after the warrant was issued, and never in an hour the clocks change.
  const arrest = (await post('/api/v1/arrests', { nameId: name.id, arrestedAt: `${iso(1)}T12:00:00` })) as {
    id: string;
    recordNumber: number;
  };
  await post(`/api/v1/arrests/${arrest.id}/open`);
  await post(`/api/v1/arrests/${arrest.id}/finalize`);
  return { arrest, warrantRecordNumber: warrant.recordNumber, last };
}
