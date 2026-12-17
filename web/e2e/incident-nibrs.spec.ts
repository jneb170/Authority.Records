// The NIBRS section of the React incident (Documents/specs/web-incidents.md, PR 6): a report of the test's own, a draft
// with a robbery charge, so no seeded incident is used up. While editing, "Add from charges" adds the offense the charge
// maps to; a victim and the unknown offender are added; the check's findings name their source; and an entry is taken
// off after a question. Every code and rule on screen is the server's (GET /api/v1/nibrs/code-lists).
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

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
  // Out of edit mode nothing changes here.
  await expect(nibrs.getByRole('button', { name: /Add offense|Add victim|Remove/ })).toHaveCount(0);
  noErrors();
});
