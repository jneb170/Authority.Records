// Supervisor review of an incident report (roadmap 1.1) on the React editor: review/ReviewSlot.tsx. The demo agency
// requires approval and allows self-approval, and every visitor is a Supervisor.
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

// A seeded draft with everything submitting needs (the Blazor review flow, scripts/demo-browser/review-flow.js, uses
// it too). Both tests leave it where a submission can start again: withdrawn, or returned. Neither uses up the seeded
// submissions, so the tests can run again on the same instance.
const readyDraft = 10007;

async function incidentId(page: Page, recordNumber: number): Promise<string> {
  await page.goto(`/app/incidents/by-number/${recordNumber}`);
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}$/);
  return new URL(page.url()).pathname.split('/').pop() ?? '';
}

async function reviewStep(page: Page, id: string, step: 'submit' | 'withdraw', body: object) {
  const anti = (await (await page.request.get('/api/v1/auth/antiforgery')).json()) as {
    headerName: string;
    requestToken: string;
  };
  return page.request.post(`/api/v1/incidents/${id}/review/${step}`, {
    headers: { [anti.headerName]: anti.requestToken },
    data: body,
  });
}

/** Withdraws a submission a failed test left waiting, so the retry and later runs start from a draft that can move. */
async function withdrawIfPending(page: Page, id: string) {
  const review = (await (await page.request.get(`/api/v1/incidents/${id}/review`)).json()) as {
    pendingReviewId?: string | null;
  };
  if (review.pendingReviewId) await reviewStep(page, id, 'withdraw', { reviewId: review.pendingReviewId, note: null });
}

test('a draft is submitted for review, read only while it waits, and withdrawn', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  const id = await incidentId(page, readyDraft);
  await withdrawIfPending(page, id);
  await page.reload();
  try {
    const review = page.getByRole('region', { name: /Supervisor review/ });
    const actions = review.getByRole('group', { name: 'Review actions' });
    // Self-approval is for a report's own authors, and this visitor has not written or changed it.
    await expect(actions.getByRole('button', { name: 'Submit for review' })).toBeVisible();
    await expect(actions.getByRole('button', { name: 'Approve my report' })).toHaveCount(0);

    await actions.getByRole('button', { name: 'Submit for review' }).click();
    // The outcome takes the focus, as the lifecycle bar's does.
    await expect(page.locator(':focus')).toContainText('Report submitted for review');
    await expect(review.getByRole('heading')).toContainText('Waiting for review');
    // Nothing on the report changes while it waits.
    await expect(page.getByRole('button', { name: /^Modify/ })).toHaveCount(0);

    await actions.getByRole('button', { name: 'Withdraw submission' }).click();
    await expect(review.getByText(/Submission withdrawn/)).toBeVisible();
    await expect(review.getByRole('heading')).not.toContainText('Waiting for review');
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
  // The author's side through the API: a visitor submits the draft for someone else's review.
  await signInAsVisitor(page);
  const id = await incidentId(page, readyDraft);
  await withdrawIfPending(page, id);
  const submitted = await reviewStep(page, id, 'submit', { approveNow: false });
  expect(submitted.status(), await submitted.text()).toBe(200);

  // Another visitor reviews it: they did not write it, so they may return it.
  const reviewer = await (await browser.newContext()).newPage();
  try {
    const noErrors = watchForErrors(reviewer);
    await signInAsVisitor(reviewer);
    await reviewer.goto(`/app/incidents/${id}`);
    const review = reviewer.getByRole('region', { name: /Supervisor review/ });
    await expect(review.getByRole('heading')).toContainText('Waiting for review');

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
    await expect(review.getByRole('heading')).toContainText('Returned');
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
  await expect(review.getByRole('heading')).toContainText('Approved');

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
