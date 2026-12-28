// The arrest report's review panel (roadmap 1.1 PR 7): hidden where the agency doesn't review arrests; the steps the
// review read allows, with Submit held while the arrest is being edited; the reason a step is withheld; the return
// comments for those who may read them. The review read and the API are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import type { ArrestReview } from './api';
import type { ArrestSendingAnswer } from './arrestDestinations';
import { ArrestReviewPanel, arrestReviewSteps, arrestWithheldReason } from './ArrestReview';

let review: ArrestReview;
let permissions: string[] = ['arrest.read', 'arrest.write', 'arrest.approve'];
let sending: ArrestSendingAnswer;
const post = vi.fn();

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestReviewQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'review'],
    queryFn: () => Promise.resolve(review),
  }),
  arrestSendingQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'sending'],
    queryFn: () => Promise.resolve(sending),
  }),
}));
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { POST: (...a: unknown[]) => post(...a) },
  unwrap: async (f: () => Promise<unknown>) => {
    await f();
    return undefined;
  },
}));

const baseReview = (actions: Record<string, boolean | string | null>, over: Partial<ArrestReview> = {}) =>
  ({
    arrestId: 'arr-1',
    approvalRequired: true,
    approvalMode: 'Supervisor',
    amendmentMode: 'Audited',
    reviewStatus: 'NotSubmitted',
    reviewStatusLabel: 'Not submitted',
    pendingReviewId: null,
    approvalWasSelf: false,
    history: [],
    amendments: [],
    changedAfterApproval: false,
    actions: {
      canSubmit: false,
      canApproveNow: false,
      canApprove: false,
      canReturn: false,
      canWithdraw: false,
      isAuthor: false,
      openNeedsApproval: true,
      closeNeedsApproval: false,
      ...actions,
    },
    ...over,
  }) as unknown as ArrestReview;

function show(held = false) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <ArrestReviewPanel arrest={{ id: 'arr-1' }} held={held} zone="America/Chicago" clock="24h" />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  post.mockReset().mockResolvedValue({});
  permissions = ['arrest.read', 'arrest.write', 'arrest.approve'];
  sending = { destinations: [], courtOrdersLeftOut: true };
});

describe('the steps', () => {
  it('offers what the review read allows, Submit only when nothing holds it', () => {
    const r = baseReview({ canSubmit: true, canApproveNow: true });
    expect(arrestReviewSteps(r, false)).toEqual(['approveNow', 'submit']);
    expect(arrestReviewSteps(r, true)).toEqual([]);
    expect(arrestReviewSteps(baseReview({ canApprove: true, canReturn: true, canWithdraw: true }), true)).toEqual([
      'approve',
      'return',
      'withdraw',
    ]);
  });

  it('names why a reviewer is not offered Approve, and nothing to someone who could never approve', () => {
    const pending = baseReview(
      { cannotApproveReason: 'You wrote or changed this arrest report, so someone else must approve it.' },
      { reviewStatus: 'Pending' },
    );
    expect(arrestWithheldReason(pending, true, true)).toMatch(/someone else must approve/);
    expect(arrestWithheldReason(pending, false, true)).toBeUndefined();
  });

  it('names why Return is not offered to an author who may approve their own arrest report (#499)', () => {
    const selfApproving = baseReview(
      {
        canApprove: true,
        canReturn: false,
        cannotReturnReason: 'You wrote or changed this arrest report. Withdraw it instead.',
      },
      { reviewStatus: 'Pending' },
    );
    expect(arrestWithheldReason(selfApproving, true, true)).toMatch(/Withdraw it instead/);
    expect(arrestWithheldReason(selfApproving, false, true)).toBeUndefined();
  });
});

describe('the panel', () => {
  it('is not shown where the agency does not review arrest reports and this one never was', async () => {
    review = baseReview({}, { approvalRequired: false, reviewStatus: 'NotRequired' });
    show();
    await new Promise((r) => setTimeout(r, 0));
    expect(screen.queryByRole('heading', { name: /Supervisor review/ })).not.toBeInTheDocument();
  });

  it('is not shown on a draft never submitted where the agency does not review arrest reports', async () => {
    review = baseReview({ openNeedsApproval: false }, { approvalRequired: false, reviewStatus: 'NotSubmitted' });
    show();
    await new Promise((r) => setTimeout(r, 0));
    expect(screen.queryByRole('heading', { name: /Supervisor review/ })).not.toBeInTheDocument();
  });

  it('submits the arrest for review', async () => {
    review = baseReview({ canSubmit: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    expect(post).toHaveBeenCalledWith('/api/v1/arrests/{id}/review/submit', {
      params: { path: { id: 'arr-1' } },
      body: { approveNow: false },
    });
    expect(await screen.findByText(/submitted for review/)).toBeInTheDocument();
  });

  it('holds Submit while the arrest is being edited, and says why', async () => {
    review = baseReview({ canSubmit: true });
    show(true);
    expect(await screen.findByText(/Save and release the arrest/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Submit for review' })).not.toBeInTheDocument();
  });

  it('asks before approving, naming the pending submission, with a confirm button of its own', async () => {
    review = baseReview(
      { canApprove: true },
      { reviewStatus: 'Pending', reviewStatusLabel: 'Waiting for review', pendingReviewId: 'rev-1' },
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Confirm approval' }));
    expect(post).toHaveBeenCalledWith('/api/v1/arrests/{id}/review/approve', {
      params: { path: { id: 'arr-1' } },
      body: { reviewId: 'rev-1', note: null },
    });
  });

  const toTheJail = (change: Partial<ArrestSendingAnswer['destinations'][number]> = {}): ArrestSendingAnswer => ({
    courtOrdersLeftOut: true,
    destinations: [
      {
        connectionId: 'con-1',
        party: 'County Jail',
        jail: null,
        answer: 'Waits',
        needs: ['Approval'],
        reasons: [],
        stopped: false,
        ...change,
      },
    ],
  });
  const pending = () =>
    baseReview(
      { canApprove: true },
      { reviewStatus: 'Pending', reviewStatusLabel: 'Waiting for review', pendingReviewId: 'rev-1' },
    );

  it('says where an approval sends the arrest, before the button and in the question', async () => {
    review = pending();
    sending = toTheJail();
    show();
    const line = await screen.findByText(/^On approval, this arrest is sent to/);
    expect(line).toHaveTextContent('On approval, this arrest is sent to County Jail.');
    expect(screen.getByText('Why?')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('It is then sent to County Jail.');
  });

  it('never says that an approval sends what it does not: something else missing, or sending stopped', async () => {
    review = pending();
    sending = toTheJail({ needs: ['Charge', 'Approval'], stopped: true });
    show();
    expect(await screen.findByText(/^On approval/)).toHaveTextContent(
      'On approval, this arrest is sent to County Jail, once it has a charge too. Sending to them is stopped right now.',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));
    expect(await screen.findByRole('alertdialog')).not.toHaveTextContent('It is then sent');
  });

  it('says nothing of sending where the rule does not wait for the approval, or nobody can approve it yet', async () => {
    review = pending();
    sending = toTheJail({ answer: 'Goes', needs: [] });
    show();
    await screen.findByRole('button', { name: 'Approve' });
    expect(screen.queryByText(/On approval/)).toBeNull();
    cleanup();
    review = baseReview({ canSubmit: true });
    sending = toTheJail();
    show();
    await screen.findByRole('button', { name: 'Submit for review' });
    expect(screen.queryByText(/On approval/)).toBeNull();
  });

  it('shows the comments of the last return where the read gives them, and says they are hidden where it does not', async () => {
    const returned = {
      reviewId: 'rev-1',
      outcome: 'Returned',
      outcomeLabel: 'Returned',
      submittedAtUtc: '2026-12-01T10:00:00Z',
      decidedAtUtc: '2026-12-01T11:00:00Z',
      decidedByName: 'Sgt. Diaz',
      isSelfApproval: false,
    };
    review = baseReview({ canSubmit: true }, {
      reviewStatus: 'Returned',
      reviewStatusLabel: 'Returned',
      history: [{ ...returned, comments: 'Add the charge.', commentsHidden: false }],
    } as Partial<ArrestReview>);
    show();
    expect(await screen.findByText('Add the charge.', { selector: 'p span' })).toBeInTheDocument();

    // A reader the read withholds the comments from sees that there are some, not what they say.
    cleanup();
    review = baseReview({}, {
      reviewStatus: 'Returned',
      reviewStatusLabel: 'Returned',
      history: [{ ...returned, comments: null, commentsHidden: true }],
    } as Partial<ArrestReview>);
    show();
    await userEvent.click(await screen.findByText(/Review history/));
    expect(
      await screen.findByText("Shown to the arrest's authors and reviewers", { exact: false }),
    ).toBeInTheDocument();
    expect(screen.queryByText('Add the charge.')).not.toBeInTheDocument();
  });

  it('lists the amendments of an approved arrest report with their reasons, and says a change asks why (#501)', async () => {
    review = baseReview({ canAmend: true, modifyNeedsAmendment: true }, {
      reviewStatus: 'Approved',
      reviewStatusLabel: 'Approved',
      approvedAtUtc: '2026-12-01T11:00:00Z',
      approvedByName: 'Sgt. Diaz',
      changedAfterApproval: true,
      amendments: [
        {
          amendmentId: 'am-1',
          userId: 'me',
          userName: 'Officer Lee',
          startedAtUtc: '2026-12-02T09:00:00Z',
          endedAtUtc: '2026-12-02T09:30:00Z',
          firstChangedAtUtc: '2026-12-02T09:10:00Z',
          reason: 'Correct the arrest time.',
          isOpen: false,
        },
      ],
    } as Partial<ArrestReview>);
    show();
    expect(await screen.findByText(/Changed after approval in an amendment/)).toBeInTheDocument();
    expect(screen.getByText(/Changing it asks why/)).toBeInTheDocument();
    await userEvent.click(screen.getByText(/Amendments after approval \(1\)/));
    expect(screen.getByText('Correct the arrest time.')).toBeInTheDocument();
    expect(screen.getByText('(changed)')).toBeInTheDocument();
  });
});
