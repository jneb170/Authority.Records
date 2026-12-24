import type { IncidentReview } from '../api';

/**
 * An approval with nothing left to do: no step for this user, and no amendment open, anybody's. The screen puts it below
 * the report's who, what, when and where (owner, 24 Dec 2026); every other review stands above them.
 */
export function isSettledReview(review: IncidentReview | undefined): boolean {
  if (review?.reviewStatus !== 'Approved') return false;
  const { canSubmit, canApprove, canReturn, canWithdraw } = review.actions;
  return !(canSubmit || canApprove || canReturn || canWithdraw) && !review.amendments.some((a) => a.isOpen);
}
