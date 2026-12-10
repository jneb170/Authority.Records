// The submission's read polls only while it is being prepared (frontend-conventions, "No polling while the user is
// idle": the build ends on its own, and the reads stop with it).
import type { Query } from '@tanstack/react-query';
import { nibrsSubmissionQuery, preparingPollMs, type NibrsSubmission, type NibrsSubmissionStatus } from './api';

const interval = (status: NibrsSubmissionStatus | undefined) => {
  const refetch = nibrsSubmissionQuery('s').refetchInterval as unknown as (q: Query<NibrsSubmission>) => number | false;
  return refetch({
    state: { data: status ? { summary: { status } } : undefined },
  } as unknown as Query<NibrsSubmission>);
};

describe('a submission’s read', () => {
  it('is read again every two seconds while it is prepared, and never otherwise', () => {
    expect(interval('Preparing')).toBe(preparingPollMs);
    expect(preparingPollMs).toBe(2000);
    for (const status of ['Prepared', 'Failed', 'Discarded', 'Sent', 'Withdrawn', 'Closed'] as const)
      expect(interval(status)).toBe(false);
    expect(interval(undefined)).toBe(false);
  });
});
