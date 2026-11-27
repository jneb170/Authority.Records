import { describe, expect, it } from 'vitest';
import type { IncidentReview } from '../api';
import { reviewSteps } from './ReviewSlot';

const review = (actions: Partial<IncidentReview['actions']>) =>
  ({
    approvalRequired: true,
    reviewStatus: 'NotSubmitted',
    history: [],
    actions: {
      canSubmit: false,
      canApproveNow: false,
      canWithdraw: false,
      canApprove: false,
      canReturn: false,
      isAuthor: false,
      openNeedsApproval: true,
      closeNeedsApproval: false,
      ...actions,
    },
  }) as unknown as IncidentReview;

describe('the review actions follow what the review read allows', () => {
  it('offers Submit, and Approve my report first where the author may approve in one step', () => {
    expect(reviewSteps(review({ canSubmit: true }), false)).toEqual(['submit']);
    expect(reviewSteps(review({ canSubmit: true, canApproveNow: true }), false)).toEqual(['approveNow', 'submit']);
  });

  it('waits to submit until the report is saved and released', () => {
    expect(reviewSteps(review({ canSubmit: true, canApproveNow: true }), true)).toEqual([]);
  });

  it('offers a reviewer Approve and Return, and the author Withdraw, only when the server says so', () => {
    expect(reviewSteps(review({ canApprove: true, canReturn: true }), false)).toEqual(['approve', 'return']);
    expect(reviewSteps(review({ canWithdraw: true }), false)).toEqual(['withdraw']);
    expect(reviewSteps(review({}), false)).toEqual([]);
    expect(reviewSteps(undefined, false)).toEqual([]);
  });
});
