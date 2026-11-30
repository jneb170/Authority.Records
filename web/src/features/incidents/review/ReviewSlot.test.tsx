// The review slot as the page shows it: Submit waits, with its reason beside it, while the readiness read lists what
// is missing; the approval's confirm button has a name of its own (not a second "Approve"). The reads are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { CurrentUser } from '../../../auth/session';
import type { Incident, IncidentReadiness, IncidentReview } from '../api';
import { ReviewSlot } from './ReviewSlot';

let review: IncidentReview;
let readiness: IncidentReadiness;
const post = vi.fn();

vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () =>
    ({ userId: 'me', permissions: ['incident.write', 'incident.approve'], roles: [] }) as unknown as CurrentUser,
}));
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  incidentReviewQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'review'],
    queryFn: () => Promise.resolve(review),
  }),
  incidentReadinessQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'readiness'],
    queryFn: () => Promise.resolve(readiness),
  }),
}));
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  api: { POST: (...a: unknown[]) => post(...a) },
  unwrap: async (f: () => Promise<unknown>) => {
    await f();
    return undefined;
  },
}));

const incident = { id: 'inc-1', isDeleted: false } as Incident;
const baseReview = (actions: Record<string, boolean>, over: Partial<IncidentReview> = {}) =>
  ({
    approvalRequired: true,
    reviewStatus: 'NotSubmitted',
    reviewStatusLabel: 'Not submitted',
    pendingReviewId: 'rev-1',
    history: [],
    amendments: [],
    actions: {
      canSubmit: false,
      canApproveNow: false,
      canApprove: false,
      canReturn: false,
      canWithdraw: false,
      ...actions,
    },
    ...over,
  }) as unknown as IncidentReview;

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <ReviewSlot incident={incident} />
    </QueryClientProvider>,
  );
}

beforeEach(() => post.mockReset().mockResolvedValue({}));

describe('Submit for review', () => {
  it('is disabled, with the reason beside it, while the report lacks what the agency requires', async () => {
    review = baseReview({ canSubmit: true });
    readiness = { isComplete: false, missing: ['Narrative'] } as IncidentReadiness;
    show();
    const button = await screen.findByRole('button', { name: 'Submit for review' });
    expect(button).toBeDisabled();
    const reason = screen.getByText('Add a narrative before submitting this report for review.');
    expect(button).toHaveAccessibleDescription(reason.textContent ?? '');
  });

  it('holds back Approve my report too, with the same reason', async () => {
    review = baseReview({ canSubmit: true, canApproveNow: true });
    readiness = { isComplete: false, missing: ['Narrative'] } as IncidentReadiness;
    show();
    expect(await screen.findByRole('button', { name: 'Approve my report' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Submit for review' })).toBeDisabled();
  });

  it('is offered once the report is complete', async () => {
    review = baseReview({ canSubmit: true });
    readiness = { isComplete: true, missing: [] } as unknown as IncidentReadiness;
    show();
    expect(await screen.findByRole('button', { name: 'Submit for review' })).toBeEnabled();
    expect(screen.queryByText(/before submitting this report/)).not.toBeInTheDocument();
  });

  it('does not hold back a reviewer’s Approve', async () => {
    review = baseReview({ canApprove: true }, { reviewStatus: 'Pending', reviewStatusLabel: 'Pending' });
    readiness = { isComplete: false, missing: ['Narrative'] } as IncidentReadiness;
    show();
    expect(await screen.findByRole('button', { name: 'Approve' })).toBeEnabled();
  });
});

describe('Approve', () => {
  it('opens a question whose confirm button is not a second "Approve"', async () => {
    review = baseReview({ canApprove: true }, { reviewStatus: 'Pending', reviewStatusLabel: 'Pending' });
    readiness = { isComplete: true, missing: [] } as unknown as IncidentReadiness;
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    expect(await screen.findByRole('button', { name: 'Confirm approval' })).toBeInTheDocument();
    expect(screen.queryAllByRole('button', { name: 'Approve' })).toHaveLength(0);
  });
});
