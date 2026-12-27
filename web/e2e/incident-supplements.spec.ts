// Supplements written from the incident (post-MVP item 3, Documents/specs/supplements-from-the-incident.md) against the
// real host: on a closed report with no case work, its writer writes a supplement from the incident's Narratives card,
// finds it on the home page among "My supplements to finish" while it is not submitted, goes back to the report from there
// and submits it; it then leaves that list and waits for review. The report is the test's own, so no other test meets it.
// The demo agency reviews supplements (the default) and allows self-approval, and every visitor is a Supervisor.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

async function send(page: Page, method: 'post' | 'put' | 'delete', url: string, data?: object) {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  const response = await page.request[method](url, { headers: { [anti.headerName]: anti.requestToken }, data });
  expect(response.ok(), `${method.toUpperCase()} ${url}: ${response.status()} ${await response.text()}`).toBe(true);
  return response;
}

/** A report of the test's own with what approval needs (when, where, a narrative), approved by its author and closed. */
async function createClosedReport(page: Page): Promise<string> {
  const created = (await (
    await send(page, 'post', '/api/v1/incidents', { description: `Supplement e2e ${Date.now()}` })
  ).json()) as { id: string; version: string; details: { incidentNum: string } };
  const location = (await (
    await send(page, 'post', '/api/v1/locations', { streetAddress: `${Date.now()} Supplement Way`, city: 'Plano' })
  ).json()) as { id: string };
  await send(page, 'post', `/api/v1/incidents/${created.id}/lock`);
  await send(page, 'put', `/api/v1/incidents/${created.id}`, {
    incidentNum: created.details.incidentNum,
    expectedVersion: created.version,
    description: 'A bicycle taken from a garage, reported by its owner.',
    locationId: location.id,
    occurredOn: new Date(Date.now() - 2 * 60 * 60 * 1000).toISOString(),
  });
  await send(page, 'post', `/api/v1/incidents/${created.id}/narratives`, {
    title: 'Initial',
    content: 'Owner reported the bicycle missing.',
  });
  await send(page, 'delete', `/api/v1/incidents/${created.id}/lock`);
  await send(page, 'post', `/api/v1/incidents/${created.id}/review/submit`, { approveNow: true });
  await send(page, 'post', `/api/v1/incidents/${created.id}/close`);
  return created.id;
}

test('a supplement written on a closed report from the incident waits on the home page until it is submitted', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await createClosedReport(page);
  await page.goto(`/app/incidents/${id}`);

  // Closed, so the report's own narratives are fixed: the card writes supplements, saved at once without the report's lock.
  const title = `Late statement ${Date.now()}`;
  // The form takes no room until it is asked for (roadmap 4.13); asked for, the focus is in its title.
  await page.getByRole('button', { name: 'Write a supplement' }).click();
  const write = page.getByRole('form', { name: 'Write supplement' });
  await expect(write.getByRole('textbox', { name: /^Title/ })).toBeFocused();
  await write.getByRole('textbox', { name: /^Title/ }).fill(title);
  await write.getByRole('textbox', { name: /^Narrative/ }).fill('The neighbour saw a man ride it away at about 2 PM.');
  await write.getByRole('button', { name: 'Write supplement' }).click();
  const supplement = page.getByRole('article', { name: new RegExp(title) });
  const review = supplement.getByRole('region', { name: /Supplement review/ });
  await expect(review).toContainText('Not submitted');

  // Home lists it among the supplements its writer still owes, and opens the report from there.
  const nav = page.getByRole('navigation', { name: 'Primary' });
  await nav.getByRole('link', { name: 'Home' }).click();
  const owed = page.getByRole('grid', { name: 'My supplements to finish' });
  // The visitor account may be shared past the demo's hourly cap of new accounts: this test's own row, by its title.
  const row = owed.getByRole('row').filter({ hasText: title });
  await expect(row).toContainText('Not submitted');
  await expect(row).toHaveAttribute('data-href', `/app/incidents/${id}`);
  await row.click();
  await expect(page).toHaveURL(new RegExp(`/app/incidents/${id}`));

  await review.getByRole('button', { name: 'Submit supplement for review' }).click();
  await expect(page.locator(':focus')).toContainText('Supplement submitted for review.');

  // Submitted, it is no longer owed: it waits for a reviewer (under self-approval its writer may decide it too).
  await nav.getByRole('link', { name: 'Home' }).click();
  await expect(
    page.getByRole('grid', { name: 'Supplements awaiting my review' }).getByRole('row').filter({ hasText: title }),
  ).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: title })).toHaveCount(1);
  noErrors();
});
