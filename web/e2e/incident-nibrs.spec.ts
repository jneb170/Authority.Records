// The NIBRS section of the React incident (Documents/specs/web-incidents.md, PR 6): a report of the test's own, a draft
// with a robbery charge, so no seeded incident is used up. While editing, "Add from charges" adds the offense the charge
// maps to; a victim and the unknown offender are added; the check's findings name their source; and an entry is taken
// off after a question. Every code and rule on screen is the server's (GET /api/v1/nibrs/code-lists). And a victim and
// an offender linked from the report's own people (usability item 6), offered before any name index search.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openPart, openRow, signInAsVisitor, watchForErrors } from './helpers';

async function headers(page: Page): Promise<Record<string, string>> {
  const t = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [t.headerName]: t.requestToken };
}

async function ok(response: { status(): number; text(): Promise<string> }) {
  const body = await response.text();
  expect([200, 201, 204], `${response.status()} ${body}`).toContain(response.status());
  return body ? (JSON.parse(body) as unknown) : undefined;
}

/** A draft of the test's own with one charge that maps to 120 Robbery alone, so "Add from charges" adds it. */
async function draftWithRobbery(page: Page): Promise<string> {
  const h = await headers(page);
  const charges = (await ok(await page.request.get('/api/v1/charges?q=robbery'))) as {
    id: string;
    ucrCode?: string | null;
    /** The NIBRS codes a DPS-mapped charge can be reported as, comma-separated; none for a catalog row of one code. */
    nibrsCandidateCodes?: string | null;
  }[];
  const robbery = charges.find(
    (c) => c.ucrCode === '120' && (c.nibrsCandidateCodes ?? '120').split(',').every((code) => code.trim() === '120'),
  );
  expect(robbery, 'a charge that maps to 120 alone').toBeTruthy();
  const created = (await ok(
    await page.request.post('/api/v1/incidents', {
      headers: h,
      data: { incidentNum: '', localNum: '', cfsNum: '', description: 'NIBRS e2e: robbery' },
    }),
  )) as { id: string; version: string; details: { incidentNum: string } };
  await ok(
    await page.request.put(`/api/v1/incidents/${created.id}`, {
      headers: h,
      data: {
        incidentNum: created.details.incidentNum,
        expectedVersion: created.version,
        localNum: '',
        cfsNum: '',
        description: 'NIBRS e2e: robbery',
        occurredOn: new Date(Date.now() - 3_600_000).toISOString(),
        chargeIdsToAdd: [robbery?.id],
      },
    }),
  );
  return created.id;
}

test('the NIBRS segments are added from the charges, given a victim and an offender, and checked', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await draftWithRobbery(page);

  // The editor takes the lock on arrival (?edit=1): the segments change while the report is edited.
  await page.goto(`/app/incidents/${id}?edit=1`);
  const nibrs = page.getByRole('region', { name: 'NIBRS', exact: true });
  await expect(nibrs.getByText(/The linked charges are reported as 120 Robbery/)).toBeVisible();
  await expect(nibrs.getByText('No Group A offense', { exact: true })).toBeVisible();

  await nibrs.getByRole('button', { name: /Add from charges/ }).click();
  await expect(nibrs.getByText('Added 120 Robbery.')).toBeVisible();
  await openRow(nibrs);
  await expect(nibrs.getByRole('heading', { name: '120 Robbery' })).toBeVisible();
  // The check now finds what the new offense lacks, each finding with its source.
  const check = nibrs.getByRole('region', { name: 'NIBRS check' });
  await expect(check.getByText(/^FBI error \d+$/).first()).toBeVisible();

  // A victim: an individual, connected to the only offense.
  await nibrs.getByRole('button', { name: /Add victim/ }).click();
  const victim = nibrs.getByRole('region', { name: 'Add a victim' });
  await expect(victim.getByRole('button', { name: /Type of victim/ })).toContainText('Individual');
  await expect(victim.getByRole('checkbox', { name: '120 Robbery' })).toBeChecked();
  await victim.getByRole('textbox', { name: /Age \(DE 26\)/ }).fill('34');
  // Escape is the agency's Release key: pressed inside the editor it releases nothing.
  await victim.getByRole('textbox', { name: /Age \(DE 26\)/ }).press('Escape');
  await expect(victim).toBeVisible();
  await expect(page.getByRole('button', { name: /^Release/ })).toBeVisible();
  await victim.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(nibrs.getByText('Victim saved.')).toBeVisible();
  await expect(nibrs.getByRole('heading', { name: 'Victim 001' })).toBeVisible();

  // Nothing is known about the offenders: offender 00, which stands alone.
  await nibrs.getByRole('button', { name: 'Nothing known (00)' }).click();
  await expect(nibrs.getByText('Nothing is known about the offenders.')).toBeVisible();
  await expect(nibrs.getByRole('button', { name: /Add offender/ })).toHaveCount(0);

  // Taken off after a question.
  await nibrs.getByRole('button', { name: /Remove offender 00/ }).click();
  const dialog = page.getByRole('alertdialog', { name: /Remove offender 00/ });
  await dialog.getByRole('button', { name: 'Remove' }).click();
  await expect(nibrs.getByText(/Removed offender 00/)).toBeVisible();
  await expect(nibrs.getByRole('button', { name: 'Nothing known (00)' })).toBeVisible();

  await page.getByRole('button', { name: /^Release/ }).click();
  // Opened, the section stays open for the visit. Closed, it is one line (roadmap 4.13, D5): what the check still finds
  // stands under it, unopened.
  await nibrs.getByRole('button', { name: 'Close NIBRS' }).click();
  await expect(nibrs.getByRole('button', { name: 'Open NIBRS' })).toBeVisible();
  await expect(nibrs.getByText(/^\d+ to fix$/)).toBeVisible();
  await expect(check.getByText(/^FBI error \d+$/).first()).toBeVisible();
  await expect(nibrs.getByRole('heading', { name: 'Victim 001' })).toHaveCount(0);
  await openRow(nibrs);
  await expect(nibrs.getByRole('heading', { name: 'Victim 001' })).toBeVisible();
  // Out of edit mode nothing changes here.
  await expect(nibrs.getByRole('button', { name: /Add offense|Add victim|Remove/ })).toHaveCount(0);
  noErrors();
});

test('a report that passes says so on one line, which its button, the Sections menu and a link open', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // The seeded burglary, read only: approved, with nothing for the check to find.
  await page.goto('/app/incidents/by-number/10000');
  const nibrs = page.getByRole('region', { name: 'NIBRS', exact: true });
  const victims = nibrs.getByRole('region', { name: 'NIBRS victims' });
  await expect(nibrs.getByText('Passes the NIBRS check')).toBeVisible();
  await expect(nibrs.getByText('Report status:')).toBeVisible();
  await expect(victims).toHaveCount(0);

  // The menu goes to the section, and opens it on the way.
  await openPart(page, 'NIBRS');
  await expect(victims).toBeVisible();
  await expect(nibrs.getByRole('region', { name: 'NIBRS check' })).toBeVisible();
  // Closed again by its button, which keeps the focus.
  await nibrs.getByRole('button', { name: 'Close NIBRS' }).press('Enter');
  await expect(victims).toHaveCount(0);
  await expect(nibrs.getByRole('button', { name: 'Open NIBRS' })).toBeFocused();

  // A link to a heading inside it, followed on the page and on arrival.
  await page.evaluate(() => (window.location.hash = 'nibrs-report-status'));
  await expect(nibrs.getByRole('heading', { name: 'Report status' })).toBeFocused();
  await page.reload();
  await expect(nibrs.getByRole('heading', { name: 'Report status' })).toBeFocused();
  await expect(victims).toBeVisible();
  noErrors();
});

/**
 * Adults of the seeded name index, put on the report in the given roles (the agency's NameInvolvementRole values);
 * answers each as the report's copy names them ("LAST, First Middle") and as a NIBRS entry does ("LAST, First").
 */
async function putOnReport(page: Page, id: string, roles: string[]): Promise<{ copy: string; entry: string }[]> {
  const h = await headers(page);
  const items = (
    (await ok(await page.request.get('/api/v1/names?NameType=Person&PageSize=50'))) as {
      items: { id: string; isUnidentified: boolean; isRetired: boolean; dateOfBirth?: string | null }[];
    }
  ).items;
  // Adults on any date, so no juvenile rule applies to the report.
  const adults = items.filter(
    (n) => !n.isUnidentified && !n.isRetired && n.dateOfBirth && new Date(n.dateOfBirth).getUTCFullYear() < 1990,
  );
  expect(adults.length, 'enough seeded adults').toBeGreaterThanOrEqual(roles.length);
  const picklist = (await ok(await page.request.get('/api/v1/picklists/NameInvolvementRole'))) as {
    id: string;
    value: string;
  }[];
  for (const [i, role] of roles.entries()) {
    const roleId = picklist.find((p) => p.value === role)?.id;
    expect(roleId, `the ${role} role`).toBeTruthy();
    await ok(
      await page.request.post(`/api/v1/incidents/${id}/persons`, {
        headers: h,
        data: { nameId: adults[i]?.id, roleId },
      }),
    );
  }
  const persons = (await ok(await page.request.get(`/api/v1/incidents/${id}/persons`))) as {
    people: {
      roleValue: string;
      snapshot: { displayName: string; lastOrBusinessName: string; firstName?: string | null };
    }[];
  };
  return roles.map((role) => {
    const s = persons.people.find((p) => p.roleValue === role)?.snapshot;
    expect(s, `the ${role} on the report`).toBeTruthy();
    return {
      copy: s?.displayName ?? '',
      entry: s?.firstName ? `${s.lastOrBusinessName}, ${s.firstName}` : (s?.lastOrBusinessName ?? ''),
    };
  });
}

test("a victim and an offender are linked from the report's own people, before any name search", async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await draftWithRobbery(page);
  const [victim0, suspect0] = await putOnReport(page, id, ['Victim', 'Suspect']);
  const victimName = victim0?.copy ?? '';
  const suspectName = suspect0?.copy ?? '';

  await page.goto(`/app/incidents/${id}?edit=1`);
  const nibrs = page.getByRole('region', { name: 'NIBRS', exact: true });
  await nibrs.getByRole('button', { name: /Add from charges/ }).click();
  await expect(nibrs.getByText('Added 120 Robbery.')).toBeVisible();
  await openRow(nibrs);

  // The victim: the report's people are offered above the name search, the victim first.
  await nibrs.getByRole('button', { name: /Add victim/ }).click();
  const victim = nibrs.getByRole('region', { name: 'Add a victim' });
  const offered = victim.getByRole('group', { name: 'Add from people on this report' });
  await expect(offered.getByRole('button').first()).toHaveAccessibleName(`Link ${victimName} (Victim 1)`);
  await offered.getByRole('button', { name: `Link ${victimName} (Victim 1)` }).click();
  await expect(victim.getByRole('link', { name: victimName })).toBeVisible();
  await victim.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(nibrs.getByText('Victim saved.')).toBeVisible();
  const victims = nibrs.getByRole('region', { name: 'NIBRS victims' });
  await expect(victims.getByRole('link', { name: victim0?.entry })).toBeVisible();

  // The offender: the suspect is offered first and takes the focus; Enter links them.
  await nibrs.getByRole('button', { name: /Add offender/ }).click();
  const offender = nibrs.getByRole('region', { name: 'Add an offender' });
  const suspect = offender.getByRole('button', { name: `Link ${suspectName} (Suspect 1)` });
  await expect(suspect).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(offender.getByRole('link', { name: suspectName })).toBeVisible();
  await offender.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(nibrs.getByText('Offender saved.')).toBeVisible();
  // The server filled the offender's age, sex and race from the person's record.
  const offenders = nibrs.getByRole('region', { name: 'NIBRS offenders' });
  await expect(offenders.getByRole('link', { name: suspect0?.entry })).toBeVisible();
  await expect(offenders.getByText(/^age \d+/)).toBeVisible();

  await page.getByRole('button', { name: /^Release/ }).click();
  noErrors();
});
