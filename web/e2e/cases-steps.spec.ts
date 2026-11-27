// The case's steps (Documents/specs/web-cases.md, "Steps"). Each test makes its own incident and opens its report,
// which opens its case, so no seeded case is used up: the demo seeds few cases in each state, and a test that changed
// one would fail on its retry and on every later run.
import type { Browser, Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

async function headers(page: Page): Promise<Record<string, string>> {
  const t = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [t.headerName]: t.requestToken };
}

async function ok(response: { status(): number; text(): Promise<string> }, expected: number[] = [200, 201, 204]) {
  const body = await response.text();
  expect(expected, `${response.status()} ${body}`).toContain(response.status());
  return body ? (JSON.parse(body) as unknown) : undefined;
}

/**
 * A report of this test's own, opened through the API the way its author would: the fields the demo agency requires
 * (occurred on, a location, a narrative), then submitted and approved at once, which the demo allows a supervisor
 * author. Opening it opens its case, which waits to be screened (the agency's intake). Answers the case's id.
 */
async function newCase(page: Page, label: string): Promise<{ caseId: string; recordNumber: number }> {
  const h = await headers(page);
  const created = (await ok(
    await page.request.post('/api/v1/incidents', {
      headers: h,
      data: { incidentNum: '', localNum: '', cfsNum: '', description: `Case steps e2e: ${label}` },
    }),
  )) as { id: string; recordNumber: number; version?: string };
  const locations = (await ok(await page.request.get('/api/v1/locations?PageSize=1'))) as {
    items?: { id: string }[];
  };
  const locationId = locations.items?.[0]?.id;
  expect(locationId, 'a seeded location').toBeTruthy();
  await ok(
    await page.request.put(`/api/v1/incidents/${created.id}`, {
      headers: h,
      data: {
        incidentNum: '',
        localNum: '',
        cfsNum: '',
        description: `Case steps e2e: ${label}`,
        locationId,
        occurredOn: new Date(Date.now() - 3_600_000).toISOString(),
      },
    }),
  );
  await ok(
    await page.request.post(`/api/v1/incidents/${created.id}/narratives`, {
      headers: h,
      data: { title: 'Initial report', content: `Written by the case steps e2e test (${label}).` },
    }),
  );
  await ok(
    await page.request.post(`/api/v1/incidents/${created.id}/review/submit`, {
      headers: h,
      data: { approveNow: true },
    }),
  );
  // The case opens in the same save as the report; its read model follows at once (in-process dispatch).
  let caseId = '';
  await expect
    .poll(async () => {
      const r = await page.request.get(`/api/v1/incidents/by-number/${created.recordNumber}/case`);
      if (r.status() !== 200) return '';
      caseId = ((await r.json()) as { summary: { id: string } }).summary.id;
      return caseId;
    })
    .not.toBe('');
  return { caseId, recordNumber: created.recordNumber };
}

const form = (page: Page, name: string) => page.getByRole('form', { name });
const toolbar = (page: Page) => page.getByRole('toolbar', { name: 'Case actions' });

async function choose(page: Page, field: RegExp, option: RegExp | string) {
  await page.getByRole('button', { name: field }).click();
  await page.getByRole('option', { name: option }).click();
}

async function secondVisitor(browser: Browser) {
  const other = await (await browser.newContext()).newPage();
  await signInAsVisitor(other);
  return other;
}

test('a supervisor screens a new case in to themselves and moves it between statuses', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'screen in');
  await page.goto(`/app/cases/${caseId}`);
  await expect(page.getByText('Waiting for a decision')).toBeVisible();

  await toolbar(page).getByRole('button', { name: 'Screen in' }).click();
  // The form's first field takes the focus.
  await expect(page.getByRole('button', { name: /Investigator/ })).toBeFocused();
  await choose(page, /Investigator/, /\(you/);
  await form(page, 'Screen in').getByRole('button', { name: 'Screen in' }).click();
  await expect(page.locator(':focus')).toContainText('Screened in and assigned.');
  await expect(page.getByRole('region', { name: 'Case summary' })).toContainText('Active');

  await toolbar(page).getByRole('button', { name: 'Change status' }).click();
  await choose(page, /New status/, 'Pending: lab');
  await form(page, 'Change status').getByRole('button', { name: 'Change status' }).click();
  await expect(page.locator(':focus')).toContainText('Status changed to Pending: lab.');
  noErrors();
});

test('the investigator asks to close, a second supervisor returns it, then approves it asked again', async ({
  page,
  browser,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const { caseId } = await newCase(page, 'approval');
  await page.goto(`/app/cases/${caseId}`);
  await toolbar(page).getByRole('button', { name: 'Screen in' }).click();
  await choose(page, /Investigator/, /\(you/);
  await form(page, 'Screen in').getByRole('button', { name: 'Screen in' }).click();
  await expect(page.locator(':focus')).toContainText('Screened in and assigned.');

  // The case's own investigator asks, supervisor or not: the agency does not let investigators approve their own.
  await toolbar(page).getByRole('button', { name: 'Ask to close' }).click();
  await choose(page, /Disposition/, 'Unfounded');
  await form(page, 'Ask to close')
    .getByRole('textbox', { name: /Explanation/ })
    .fill('No offense occurred.');
  await form(page, 'Ask to close').getByRole('button', { name: 'Send for approval' }).click();
  await expect(page.locator(':focus')).toContainText('Closure sent for approval.');
  await expect(toolbar(page).getByRole('button', { name: 'Approve closure' })).toHaveCount(0);

  const reviewer = await secondVisitor(browser);
  const reviewerErrors = watchForErrors(reviewer);
  await reviewer.goto(`/app/cases/${caseId}`);
  await toolbar(reviewer).getByRole('button', { name: 'Return request' }).click();
  await form(reviewer, 'Return request')
    .getByRole('textbox', { name: /What still has to be done/ })
    .fill('Interview the neighbour first.');
  await form(reviewer, 'Return request').getByRole('button', { name: 'Return to investigator' }).click();
  await expect(reviewer.locator(':focus')).toContainText('Request returned');

  await page.reload();
  await expect(page.getByText('Interview the neighbour first.')).toBeVisible();
  await toolbar(page).getByRole('button', { name: 'Ask to close' }).click();
  // Asking again starts from what was asked before.
  await expect(form(page, 'Ask to close').getByRole('textbox', { name: /Explanation/ })).toHaveValue(
    'No offense occurred.',
  );
  await form(page, 'Ask to close').getByRole('button', { name: 'Send for approval' }).click();
  await expect(page.locator(':focus')).toContainText('Closure sent for approval.');

  await reviewer.reload();
  await toolbar(reviewer).getByRole('button', { name: 'Approve closure' }).click();
  await form(reviewer, 'Approve closure').getByRole('button', { name: 'Approve closure' }).click();
  await expect(reviewer.locator(':focus')).toContainText('Closure approved. The case is closed.');
  await expect(toolbar(reviewer).getByRole('button', { name: 'Reopen' })).toBeVisible();
  reviewerErrors();
  noErrors();
  await reviewer.context().close();
});
