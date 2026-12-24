// The family violence section of the React incident (Documents/specs/family-violence.md, PR 2), on a draft of the test's
// own: an assault of a family member is a sign of it, so the report asks for the section before it is submitted; the
// officer answers it while editing, for the victim the report already names; and what is still owed is said until it is
// done. The law beside each question, the answers and who can be listed are the server's.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { fillDateTime, signInAsVisitor, watchForErrors } from './helpers';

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

/** The day of the report: its noon is 18:00 UTC, on the agency's clock (US Central standard time). */
const occurredDay = '2026-12-01';

/** A draft with a charge that is family violence by its own statute, a victim and a suspect. */
async function familyViolenceDraft(page: Page): Promise<string> {
  const h = await headers(page);
  const charges = (await ok(await page.request.get('/api/v1/charges?q=22.01(b)(2)(B)'))) as {
    id: string;
    statuteCitation?: string | null;
  }[];
  const charge = charges.find((c) => c.statuteCitation === '22.01(b)(2)(B)');
  expect(charge, 'the assault of a family member that impedes breathing').toBeTruthy();
  const report = { localNum: '', cfsNum: '', description: 'Family violence e2e' };
  const created = (await ok(
    await page.request.post('/api/v1/incidents', { headers: h, data: { incidentNum: '', ...report } }),
  )) as { id: string; version: string; details: { incidentNum: string } };
  await ok(
    await page.request.put(`/api/v1/incidents/${created.id}`, {
      headers: h,
      data: {
        ...report,
        incidentNum: created.details.incidentNum,
        expectedVersion: created.version,
        occurredOn: `${occurredDay}T18:00:00Z`,
        chargeIdsToAdd: [charge?.id],
      },
    }),
  );
  const names = (
    (await ok(await page.request.get('/api/v1/names?NameType=Person&PageSize=50'))) as {
      items: { id: string; isUnidentified: boolean; isRetired: boolean; dateOfBirth?: string | null }[];
    }
  ).items.filter((n) => !n.isUnidentified && !n.isRetired && n.dateOfBirth && Number(n.dateOfBirth.slice(0, 4)) < 1990);
  const roles = (await ok(await page.request.get('/api/v1/picklists/NameInvolvementRole'))) as {
    id: string;
    value: string;
  }[];
  for (const [i, role] of ['Victim', 'Suspect'].entries())
    await ok(
      await page.request.post(`/api/v1/incidents/${created.id}/persons`, {
        headers: h,
        data: { nameId: names[i]?.id, roleId: roles.find((r) => r.value === role)?.id },
      }),
    );
  return created.id;
}

test('a family violence report asks for its section, and says what is owed until it is done', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await familyViolenceDraft(page);
  await page.goto(`/app/incidents/${id}?edit=1`);

  const section = page.getByRole('region', { name: 'Family violence', exact: true });
  // Owed before the report is submitted: the checklist's link goes to the section.
  await page.getByRole('link', { name: 'the family violence section' }).first().click();
  await expect(section.getByRole('heading', { name: 'Family violence' })).toBeFocused();

  await section.getByRole('button', { name: 'Answer the family violence section' }).click();
  await section
    .getByRole('radiogroup', { name: /^Is this family violence\?/ })
    .getByText('Yes', { exact: false })
    .first()
    .click();
  // The victim is listed already; the suspect cannot be.
  await expect(section.getByRole('checkbox')).toHaveCount(1);
  await expect(section.getByRole('checkbox', { name: /^Victim 1/ })).toBeChecked();
  // What is typed here holds the report's own Submit and Save.
  await section
    .getByRole('radiogroup', { name: /^Breathing or circulation impeded/ })
    .getByText('Yes', { exact: true })
    .click();
  await section.getByRole('button', { name: 'Save the family violence section' }).click();
  await expect(section.getByText('The family violence section is saved.')).toBeVisible();

  const owed = section.getByRole('list', { name: 'What is still owed, and what to know' });
  const notice = owed.getByRole('listitem').filter({ hasText: 'Written notice' });
  await expect(notice).toContainText('Victim 1');
  await expect(owed.getByRole('listitem').filter({ hasText: 'Breathing impeded' })).toContainText('22.01');
  // An answer without the notice does not complete the section.
  await expect(page.getByRole('link', { name: 'the family violence section' }).first()).toBeVisible();

  await section.getByRole('button', { name: 'Change the family violence section' }).click();
  await section
    .getByRole('radiogroup', { name: /^Written notice given to the victim\?/ })
    .getByText('Yes', { exact: true })
    .click();
  await fillDateTime(section, 'Written notice given', `${occurredDay}T12:40`);
  await section.getByRole('button', { name: 'Save the family violence section' }).click();
  await expect(notice).toHaveCount(0);
  await expect(page.getByRole('link', { name: 'the family violence section' })).toHaveCount(0);

  // Out of edit mode the section is read only.
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(section.getByRole('button', { name: /family violence section/ })).toHaveCount(0);
  noErrors();
});
