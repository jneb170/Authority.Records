// The property in the React incident's NIBRS section (roadmap 1.10N PR 7, the specification's "Front end"): a draft of the
// test's own with an attempted burglary, so no seeded incident is used up. The None reported without being asked shows as
// derived (D9); answering None replaces it, by its own request (D16), and clearing the answer brings it back; once the
// burglary is completed and a stolen item is on the report, the derived None is gone and the panel and the offense name
// the item. Every code and rule on screen is the server's.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { openRow, signInAsVisitor, watchForErrors } from './helpers';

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

const burglary = (attemptedCompleted: 'A' | 'C') => ({
  attemptedCompleted,
  offenderSuspectedOfUsing: ['N'],
  biasMotivations: ['88'],
  locationType: '20',
  methodOfEntry: 'F',
});

/** A draft of the test's own with an attempted burglary on its NIBRS report. */
async function draftWithAttemptedBurglary(page: Page): Promise<{ id: string; offenseId: string }> {
  const h = await headers(page);
  const created = (await ok(
    await page.request.post('/api/v1/incidents', {
      headers: h,
      data: { incidentNum: '', localNum: '', cfsNum: '', description: 'NIBRS e2e: attempted burglary' },
    }),
  )) as { id: string };
  const offense = (await ok(
    await page.request.post(`/api/v1/incidents/${created.id}/nibrs/offenses`, {
      headers: h,
      data: { offenseCode: '220', details: burglary('A') },
    }),
  )) as { id: string };
  return { id: created.id, offenseId: offense.id };
}

/** Completes the burglary and puts a stolen laptop on the report, as the Property section would. */
async function completeWithStolenItem(page: Page, id: string, offenseId: string) {
  const h = await headers(page);
  await ok(
    await page.request.put(`/api/v1/incidents/${id}/nibrs/offenses/${offenseId}`, {
      headers: h,
      data: { offenseCode: '220', details: burglary('C') },
    }),
  );
  const roles = (await ok(await page.request.get('/api/v1/picklists/PropertyInvolvementRole'))) as {
    id: string;
    value: string;
  }[];
  const stolen = roles.find((r) => r.value === '7');
  expect(stolen, 'the Stolen role').toBeTruthy();
  const item = (await ok(
    await page.request.post('/api/v1/property', {
      headers: h,
      data: {
        details: { propertyDescriptionCode: '07', isIdentifiable: false, serialNumberState: 'None', make: 'Acme' },
      },
    }),
  )) as { id: string };
  await ok(
    await page.request.post(`/api/v1/incidents/${id}/property`, {
      headers: h,
      data: { propertyItemId: item.id, roleId: stolen?.id, facts: { value: 900 } },
    }),
  );
}

test('the derived None of an attempted burglary, answered None, then gone once it is completed with an item', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { id, offenseId } = await draftWithAttemptedBurglary(page);

  // The editor takes the lock on arrival (?edit=1): the answers change while the report is edited.
  await page.goto(`/app/incidents/${id}?edit=1`);
  const nibrs = page.getByRole('region', { name: 'NIBRS', exact: true });
  const offense = nibrs.getByRole('listitem').filter({ has: page.getByRole('heading', { name: /^220 Burglary/ }) });
  const property = nibrs.getByRole('region', { name: 'Property (Segment 3)' });
  // One line while it is edited too (roadmap 4.13, D6): opened once the check has answered and the lock is held.
  await expect(page.getByText('You are editing')).toBeVisible();
  await expect(nibrs.getByText(/^\d+ to fix$/)).toBeVisible();
  await openRow(nibrs);
  await expect(offense.getByText('None (derived: every offense that uses property was attempted)')).toBeVisible();
  await expect(property.getByRole('heading', { name: '1 = None' })).toBeVisible();
  await expect(property.getByText('Derived', { exact: true })).toBeVisible();

  // Answered None: reported because the officer said so, no longer derived.
  await offense.getByRole('button', { name: /Property involved/ }).click();
  await page.getByRole('option', { name: 'None', exact: true }).click();
  await expect(nibrs.getByText(/Property involved in 220 Burglary.*: None\./)).toBeVisible();
  await expect(property.getByRole('heading', { name: '1 = None' })).toBeVisible();
  await expect(property.getByText('Derived', { exact: true })).toHaveCount(0);

  // Cleared: the derived None is back.
  await offense.getByRole('button', { name: /Property involved/ }).click();
  await page.getByRole('option', { name: 'Not answered' }).click();
  await expect(nibrs.getByText(/Property involved in 220 Burglary.*: not answered\./)).toBeVisible();
  await expect(offense.getByText('None (derived: every offense that uses property was attempted)')).toBeVisible();

  // Completed, with a stolen item on the report: what is reported is the item, nothing derived.
  await completeWithStolenItem(page, id, offenseId);
  await page.reload();
  // Reloaded, the report is read, and its state report is one line that opens (roadmap 4.13, D5).
  await expect(nibrs.getByText(/^\d+ to fix$/)).toBeVisible();
  await openRow(nibrs);
  await expect(property.getByRole('heading', { name: '7 = Stolen/Etc.' })).toBeVisible();
  await expect(property.getByText(/07 = Computer Hardware\/Software: \$900 · item 1/)).toBeVisible();
  await expect(property.getByText('Derived', { exact: true })).toHaveCount(0);
  await expect(offense.getByText(/The property on the report: item 1/)).toBeVisible();
  await expect(offense.getByText(/derived/)).toHaveCount(0);
  noErrors();
});
