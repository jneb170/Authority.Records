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
  // A Supervisor in a self-approval agency may approve their own report as well as send it to someone else.
  await expect(actions.getByRole('button', { name: 'Approve my report' })).toBeVisible();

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
