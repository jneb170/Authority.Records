// Supervisor review of an incident report (roadmap 1.1) on the React editor: review/ReviewSlot.tsx. The demo agency
// requires approval and allows self-approval, and every visitor is a Supervisor.
import { expect, test } from '@playwright/test';
import { signInAsVisitor, watchForErrors } from './helpers';

// A seeded draft with everything submitting needs (the Blazor review flow, scripts/demo-browser/review-flow.js, uses
// it too). The test leaves it as it found it: submitted, then withdrawn.
const readyDraft = 10007;

test('a draft is submitted for review, read only while it waits, and withdrawn', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto(`/app/incidents/by-number/${readyDraft}`);
  const review = page.getByRole('region', { name: /Supervisor review/ });
  await expect(review).toContainText('Not submitted');
  const actions = review.getByRole('group', { name: 'Review actions' });
  // Self-approval is for a report's own authors, and this visitor has not written or changed it.
  await expect(actions.getByRole('button', { name: 'Approve my report' })).toHaveCount(0);

  await actions.getByRole('button', { name: 'Submit for review' }).click();
  await expect(review.getByText(/Report submitted for review/)).toBeVisible();
  await expect(page.getByText('Waiting for review').first()).toBeVisible();
  await expect(review.getByRole('heading')).toContainText('Waiting for review');
  // Nothing on the report changes while it waits.
  await expect(page.getByRole('button', { name: /^Modify/ })).toHaveCount(0);

  await actions.getByRole('button', { name: 'Withdraw submission' }).click();
  await expect(review.getByText(/Submission withdrawn/)).toBeVisible();
  await expect(review).toContainText('Not submitted');
  await expect(page.getByRole('button', { name: /^Modify/ })).toBeVisible();
  await expect(review.getByText(/^Review history \(\d+\)$/)).toBeVisible();
  noErrors();
});

test('a reviewer returns a submitted report with what to fix, which its history then shows', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // One of the seeded submissions waiting for review (the demo seeds two; each run of this test returns one).
  const awaiting = (await (await page.request.get('/api/v1/incidents/reviews/awaiting?PageSize=1')).json()) as {
    items: { incidentId: string }[];
  };
  expect(awaiting.items.length, 'a seeded submission is waiting for review: run on a fresh demo').toBeGreaterThan(0);
  await page.goto(`/app/incidents/${awaiting.items[0].incidentId}`);
  const review = page.getByRole('region', { name: /Supervisor review/ });
  await expect(review.getByRole('heading')).toContainText('Waiting for review');

  await review.getByRole('button', { name: 'Return to author' }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Return this report?' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Return' }).click();
  await expect(dialog.getByText('Say what the author must fix.')).toBeVisible();
  const comments = `Add where the damage was reported from (${Date.now()}).`;
  await dialog.getByRole('textbox', { name: /What must be fixed/ }).fill(comments);
  await dialog.getByRole('button', { name: 'Return' }).click();

  await expect(review.getByText('Report returned to its author.')).toBeVisible();
  await expect(review.getByRole('heading')).toContainText('Returned');
  await review.getByText(/^Review history/).click();
  await expect(review.getByRole('cell', { name: comments })).toBeVisible();
  noErrors();
});
