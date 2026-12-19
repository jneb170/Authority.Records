// Supervisor review of an incident report (roadmap 1.1) on the React editor: review/ReviewSlot.tsx. The demo agency
// requires approval and allows self-approval, and every visitor is a Supervisor.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

/** The antiforgery header the API asks of an unsafe request. */
async function antiforgery(page: Page): Promise<Record<string, string>> {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return { [anti.headerName]: anti.requestToken };
}

/**
 * A draft of the test's own with everything submitting needs (a location, when it occurred, a narrative), written by
 * `page`'s visitor over the API. Not a seeded draft: another spec or the crawl may hold a seeded report's lock (a
 * release on closing the page can be lost on a busy runner), and a test that left a submission behind would block the
 * next run.
 */
async function createReadyDraft(page: Page): Promise<string> {
  const headers = await antiforgery(page);
  const send = async (method: 'post' | 'put' | 'delete', url: string, data?: object) => {
    const response = await page.request[method](url, { headers, data });
    expect(response.ok(), `${method.toUpperCase()} ${url}: ${response.status()} ${await response.text()}`).toBe(true);
    return response;
  };
  const created = (await (
    await send('post', '/api/v1/incidents', { description: `Review e2e ${Date.now()}` })
  ).json()) as { id: string; version: string; details: { incidentNum: string } };
  const location = (await (
    await send('post', '/api/v1/locations', { streetAddress: `${Date.now()} Review Way`, city: 'Plano' })
  ).json()) as { id: string };
  await send('post', `/api/v1/incidents/${created.id}/lock`);
  await send('put', `/api/v1/incidents/${created.id}`, {
    incidentNum: created.details.incidentNum,
    expectedVersion: created.version,
    description: 'Damage to a parked car, reported by its owner.',
    locationId: location.id,
    occurredOn: new Date(Date.now() - 60 * 60 * 1000).toISOString(),
  });
  await send('post', `/api/v1/incidents/${created.id}/narratives`, { title: 'Initial', content: 'Officer arrived.' });
  await send('delete', `/api/v1/incidents/${created.id}/lock`);
  return created.id;
}

async function reviewStep(page: Page, id: string, step: 'submit' | 'withdraw', body: object) {
  return page.request.post(`/api/v1/incidents/${id}/review/${step}`, { headers: await antiforgery(page), data: body });
}

/** Withdraws a submission a failed test left waiting, so the report is left as a draft that can move. */
async function withdrawIfPending(page: Page, id: string) {
  const review = (await (await page.request.get(`/api/v1/incidents/${id}/review`)).json()) as {
    pendingReviewId?: string | null;
  };
  if (review.pendingReviewId) await reviewStep(page, id, 'withdraw', { reviewId: review.pendingReviewId, note: null });
}

test('a draft is submitted for review, read only while it waits, and withdrawn', async ({ page, browser }) => {
  const noErrors = watchForErrors(page);
  // Another visitor writes the draft, so this one has not written or changed it.
  const author = await (await browser.newContext()).newPage();
  await signInAsVisitor(author);
  const id = await createReadyDraft(author);
  await author.context().close();
  await signInAsVisitor(page);
  await page.goto(`/app/incidents/${id}`);
  try {
    const review = page.getByRole('region', { name: /Supervisor review/ });
    const actions = review.getByRole('group', { name: 'Review actions' });
    // Self-approval is for a report's own authors, and this visitor has not written or changed it.
    await expect(actions.getByRole('button', { name: 'Submit for review' })).toBeVisible();
    await expect(actions.getByRole('button', { name: 'Approve my report' })).toHaveCount(0);

    await actions.getByRole('button', { name: 'Submit for review' }).click();
    // The outcome takes the focus, as the lifecycle bar's does.
    await expect(page.locator(':focus')).toContainText('Report submitted for review');
    await expect(review.getByRole('heading').first()).toContainText('Waiting for review');
    // Nothing on the report changes while it waits.
    await expect(page.getByRole('button', { name: /^Modify/ })).toHaveCount(0);

    await actions.getByRole('button', { name: 'Withdraw submission' }).click();
    await expect(review.getByText(/Submission withdrawn/)).toBeVisible();
    await expect(review.getByRole('heading').first()).not.toContainText('Waiting for review');
    await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
    await expect(review.getByText(/^Review history \(\d+\)$/)).toBeVisible();
    noErrors();
  } finally {
    await withdrawIfPending(page, id);
  }
});

test('a reviewer returns a submitted report with what to fix, which the report then shows', async ({
  page,
  browser,
}) => {
  // The author's side through the API: a visitor writes a draft and submits it for someone else's review.
  await signInAsVisitor(page);
  const id = await createReadyDraft(page);
  const submitted = await reviewStep(page, id, 'submit', { approveNow: false });
  expect(submitted.status(), await submitted.text()).toBe(200);

  // Another visitor reviews it: they did not write it, so they may return it.
  const reviewer = await (await browser.newContext()).newPage();
  try {
    const noErrors = watchForErrors(reviewer);
    await signInAsVisitor(reviewer);
    await reviewer.goto(`/app/incidents/${id}`);
    const review = reviewer.getByRole('region', { name: /Supervisor review/ });
    await expect(review.getByRole('heading').first()).toContainText('Waiting for review');

    await review.getByRole('button', { name: 'Return to author' }).click();
    const dialog = reviewer.getByRole('alertdialog', { name: 'Return this report?' });
    // The dialog asks for the comments, so the field has the focus.
    const field = dialog.getByRole('textbox', { name: /What must be fixed/ });
    await expect(field).toBeFocused();
    await dialog.getByRole('button', { name: 'Return' }).click();
    await expect(dialog.getByText('Say what the author must fix.')).toBeVisible();
    await expect(field).toBeFocused();
    const comments = `Add where the damage was reported from (${Date.now()}).`;
    await field.fill(comments);
    await dialog.getByRole('button', { name: 'Return' }).click();

    await expect(reviewer.locator(':focus')).toContainText('Report returned to its author.');
    await expect(review.getByRole('heading').first()).toContainText('Returned');
    // The reviewer reads the comments back: in the returned note, and in the history.
    await expect(review.getByText(comments).first()).toBeVisible();
    await review.getByText(/^Review history/).click();
    await expect(review.getByRole('cell', { name: comments })).toBeVisible();
    noErrors();
  } finally {
    await withdrawIfPending(page, id);
    await reviewer.context().close();
  }
});

test('a reviewer approves a submitted report, which opens it', async ({ page, browser }) => {
  // The author's side through the API: a visitor writes a draft and submits it for someone else's review.
  await signInAsVisitor(page);
  const id = await createReadyDraft(page);
  const submitted = await reviewStep(page, id, 'submit', { approveNow: false });
  expect(submitted.status(), await submitted.text()).toBe(200);

  // Another visitor reviews it: they did not write it, so theirs is a review, not a self-approval.
  const reviewer = await (await browser.newContext()).newPage();
  try {
    const noErrors = watchForErrors(reviewer);
    await signInAsVisitor(reviewer);
    await reviewer.goto(`/app/incidents/${id}`);
    const review = reviewer.getByRole('region', { name: /Supervisor review/ });
    await expect(review.getByRole('heading').first()).toContainText('Waiting for review');
    // The status beside the page's heading.
    const status = reviewer.locator('[data-page-heading] + div');
    await expect(status.getByText('Draft', { exact: true })).toBeVisible();
    // Beside Approve and Return, what the reviewer checks first (usability item 11): the draft holds what the agency
    // requires, and has no Group A offense for the NIBRS check.
    const checks = review.getByRole('region', { name: 'Before you decide' });
    await expect(checks.getByText('Everything your agency requires is on the report.')).toBeVisible();
    await expect(checks.getByText('The NIBRS check has no Group A offense to check.')).toBeVisible();

    await review
      .getByRole('group', { name: 'Review actions' })
      .getByRole('button', { name: 'Approve', exact: true })
      .click();
    const dialog = reviewer.getByRole('alertdialog', { name: 'Approve this report?' });
    await expect(dialog.getByText('A draft is opened by the approval and becomes part of the record.')).toBeVisible();
    await dialog.getByRole('button', { name: 'Confirm approval' }).click();

    // The outcome takes the focus; the slot says who approved it, and the draft is now open.
    await expect(reviewer.locator(':focus')).toContainText('Report approved.');
    await expect(review.getByRole('heading').first()).toContainText('Approved');
    await expect(review.getByRole('heading').first()).not.toContainText('self-approved');
    await expect(review.getByText(/^Approved by .+ on /)).toBeVisible();
    await expect(status.getByText('Open', { exact: true })).toBeVisible();
    // The server agrees: the report is open.
    const incident = (await (await reviewer.request.get(`/api/v1/incidents/${id}`)).json()) as { status: string };
    expect(incident.status).toBe('Open');
    noErrors();

    // Leaves no approved report at the top of the list: later specs (incidents.spec.ts) open the newest Draft or Open
    // report nobody holds and press Modify, which on an approved report asks why first. Voiding takes it out of them.
    const voided = await reviewer.request.post(`/api/v1/incidents/${id}/void`, {
      headers: await antiforgery(reviewer),
      data: { reason: 'Written by the review e2e; voided so later specs do not open it.' },
    });
    expect(voided.ok(), `void: ${voided.status()} ${await voided.text()}`).toBe(true);
  } finally {
    await withdrawIfPending(page, id);
    await reviewer.context().close();
  }
});

test('Modify on an approved report asks why, opens an amendment and edits, and the report lists it', async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // A seeded open report nobody holds: the demo approves every seeded report.
  await page
    .locator('[role="row"][data-href]')
    .filter({ hasText: 'Not locked' })
    .filter({ has: page.getByRole('gridcell').filter({ hasText: /^Open$/ }) })
    .first()
    .click();
  const review = page.getByRole('region', { name: /Supervisor review/ });
  await expect(review.getByRole('heading').first()).toContainText('Approved');

  const modify = page.getByRole('button', { name: /^Modify/ });
  await modify.click();
  const dialog = page.getByRole('dialog', { name: 'Change an approved report?' });
  const field = dialog.getByRole('textbox', { name: /Why are you changing it/ });
  await expect(field).toBeFocused();
  // Escape changes nothing, and focus goes back to Modify.
  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  await expect(modify).toBeFocused();
  await expect(page.getByText('You are editing')).toHaveCount(0);
  await modify.click();
  await expect(field).toBeFocused();
  // A reason is required, and said on the field.
  await dialog.getByRole('button', { name: 'Change the report' }).click();
  await expect(dialog.getByText('Say why you are changing this approved report.')).toBeVisible();
  const reason = `Correct the time it occurred (${Date.now()}).`;
  await field.fill(reason);
  await dialog.getByRole('button', { name: 'Change the report' }).click();

  await expect(page.getByText('You are editing')).toBeVisible();
  // The Modify button that opened the dialog is gone: focus goes to the form's first field.
  await expect(page.locator('#incident :focus')).toHaveCount(1);
  // An approved report's own narratives are fixed, even in an amendment.
  await expect(page.getByText(/its narratives are fixed/)).toBeVisible();
  await review.getByText(/^Amendments after approval/).click();
  // This test's own amendment: earlier runs and other specs leave theirs on the same report.
  const amendment = review.getByRole('listitem').filter({ hasText: reason });
  await expect(amendment).toContainText('(being changed now)');

  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByText('You are editing')).toHaveCount(0);
  await expect(amendment).toContainText('(nothing changed)');
  noErrors();
});
