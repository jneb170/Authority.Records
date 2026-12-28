import type { IncidentReview } from '../api';

/** What the reviews of an incident and of an arrest have alike. */
type Review = Pick<IncidentReview, 'reviewStatus'> & {
  actions: Pick<IncidentReview['actions'], 'canSubmit' | 'canApprove' | 'canReturn' | 'canWithdraw'>;
  amendments: { isOpen: boolean }[];
};

/**
 * An approval with nothing left to do: no step for this user, and no amendment open, anybody's. The screen puts it below
 * the record's who, what, when and where (owner, 24 Dec 2026); every other review stands above them.
 */
export function isSettledReview(review: Review | undefined): boolean {
  if (review?.reviewStatus !== 'Approved') return false;
  const { canSubmit, canApprove, canReturn, canWithdraw } = review.actions;
  return !(canSubmit || canApprove || canReturn || canWithdraw) && !review.amendments.some((a) => a.isOpen);
}
