import type { IncidentReview } from '../api';
import { isSettledReview } from './isSettledReview';

const review = (over: object = {}, actions: object = {}) =>
  ({ reviewStatus: 'Approved', amendments: [], actions, ...over }) as unknown as IncidentReview;

describe('isSettledReview', () => {
  it('is an approval with no step for this user and no amendment open', () => {
    expect(isSettledReview(review())).toBe(true);
    // To amend is Modify's to offer, not a step of the review; an amendment that ended is history.
    expect(isSettledReview(review({ amendments: [{ isOpen: false }] }, { canAmend: true }))).toBe(true);
  });

  it.each(['NotRequired', 'NotSubmitted', 'Pending', 'Returned', 'Amended', 'Reopened'])('is not %s', (reviewStatus) =>
    expect(isSettledReview(review({ reviewStatus }))).toBe(false),
  );

  it.each(['canSubmit', 'canApprove', 'canReturn', 'canWithdraw'])('is not an approval with %s', (step) =>
    expect(isSettledReview(review({}, { [step]: true }))).toBe(false),
  );

  it('is not while anybody is amending the report, nor before the review was read', () => {
    expect(isSettledReview(review({ amendments: [{ isOpen: true, userId: 'someone else' }] }))).toBe(false);
    expect(isSettledReview(undefined)).toBe(false);
  });
});
