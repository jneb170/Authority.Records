import { describe, expect, it } from 'vitest';
import type { IncidentReview } from '../api';
import { reviewSteps, submitBlockedReason, withheldReason } from './ReviewSlot';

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
    expect(reviewSteps(review({ canSubmit: true }), undefined)).toEqual(['submit']);
    expect(reviewSteps(review({ canSubmit: true, canApproveNow: true }), undefined)).toEqual(['approveNow', 'submit']);
  });

  it('waits to submit until the report is saved and released, and while someone else holds it', () => {
    expect(reviewSteps(review({ canSubmit: true, canApproveNow: true }), 'editing')).toEqual([]);
    expect(reviewSteps(review({ canSubmit: true }), 'heldByOther')).toEqual([]);
    // An Add person or Add property form holding input is saved by itself: submitting waits for it.
    expect(reviewSteps(review({ canSubmit: true }), 'adding')).toEqual([]);
    // A reviewer's steps do not wait on the record lock: the server takes no lock for them.
    expect(reviewSteps(review({ canApprove: true, canReturn: true }), 'heldByOther')).toEqual(['approve', 'return']);
  });

  it('offers a reviewer Approve and Return, and the author Withdraw, only when the server says so', () => {
    expect(reviewSteps(review({ canApprove: true, canReturn: true }), undefined)).toEqual(['approve', 'return']);
    expect(reviewSteps(review({ canWithdraw: true }), undefined)).toEqual(['withdraw']);
    expect(reviewSteps(review({}), undefined)).toEqual([]);
    expect(reviewSteps(undefined, undefined)).toEqual([]);
  });
});

describe('a step this user would expect but is not offered says why, as the review read words it', () => {
  const pending = (actions: Partial<IncidentReview['actions']>) =>
    ({ ...review(actions), reviewStatus: 'Pending' }) as IncidentReview;

  it('tells someone who may approve reports why they cannot approve this one', () => {
    const r = pending({ cannotApproveReason: 'You wrote or changed this report.' });
    expect(withheldReason(r, true, true)).toBe('You wrote or changed this report.');
    expect(withheldReason(r, false, true)).toBeUndefined();
    expect(withheldReason(pending({ canApprove: true, cannotApproveReason: 'x' }), true, true)).toBeUndefined();
  });

  it('tells an author who may approve their own report why Return is not offered, and nobody else (#499)', () => {
    const r = pending({
      canApprove: true,
      canReturn: false,
      cannotReturnReason: 'You wrote or changed this report. Withdraw it instead.',
    });
    expect(withheldReason(r, true, true)).toBe('You wrote or changed this report. Withdraw it instead.');
    expect(withheldReason(r, false, true)).toBeUndefined();
    expect(
      withheldReason(pending({ canApprove: true, canReturn: true, cannotReturnReason: 'x' }), true, true),
    ).toBeUndefined();
  });

  it('tells a writer why a report that needs approval cannot be submitted, and nobody else', () => {
    const r = review({ cannotSubmitReason: 'Fill in the required fields first.' });
    expect(withheldReason(r, false, true)).toBe('Fill in the required fields first.');
    expect(withheldReason(r, true, false)).toBeUndefined();
    expect(withheldReason(review({ canSubmit: true, cannotSubmitReason: 'x' }), false, true)).toBeUndefined();
  });
});

describe('submitting waits while the readiness read lists what is missing', () => {
  const readiness = (missing: string[]) => ({ isComplete: missing.length === 0, missing }) as never;

  it('says what to add, in the readiness panel’s words', () => {
    expect(submitBlockedReason(readiness(['Narrative']))).toBe(
      'Add a narrative before submitting this report for review.',
    );
    expect(submitBlockedReason(readiness(['Location', 'Charge']))).toBe(
      'Add a location and an offense before submitting this report for review.',
    );
  });

  it('holds nothing back when the report is complete or the read has not answered', () => {
    expect(submitBlockedReason(readiness([]))).toBeUndefined();
    expect(submitBlockedReason(undefined)).toBeUndefined();
  });
});
