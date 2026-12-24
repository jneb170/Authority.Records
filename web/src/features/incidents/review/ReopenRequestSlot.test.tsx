// Reopen on request (1.1 PR 8) as the incident editor shows it: the steps follow the review read's actions, each sends
// its own route with the request the user read, a reason is asked before a request or a decline, and a decline's reason
// hidden from this reader says so. The reads and the API are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { CurrentUser } from '../../../auth/session';
import type { Incident, IncidentReview } from '../api';
import { incidentSections } from '../incidentSections';
import { ReopenRequestSlot, reopenSteps } from './ReopenRequestSlot';

let review: IncidentReview;
let permissions: string[] = [];
const post = vi.fn();

vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  incidentReviewQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'review'],
    queryFn: () => Promise.resolve(review),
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

const incident = { id: 'inc-1', isDeleted: false, status: 'Closed' } as Incident;
const pendingRequest = {
  requestId: 'req-1',
  requestedByUserId: 'officer',
  requestedByName: 'Officer Diaz',
  requestedAtUtc: '2026-12-01T15:00:00Z',
  reason: 'The victim’s address is wrong.',
  outcome: 'Pending',
  outcomeLabel: 'Waiting for a decision',
  decidedByUserId: null,
  decidedByName: null,
  decidedAtUtc: null,
  declineReason: null,
  declineReasonHidden: false,
};
const reviewWith = (actions: Record<string, unknown>, over: Partial<IncidentReview> = {}) =>
  ({
    approvalRequired: true,
    reviewStatus: 'Approved',
    reviewStatusLabel: 'Approved',
    history: [],
    amendments: [],
    pendingReopenRequestId: null,
    reopenRequests: [],
    actions: {
      canRequestReopen: false,
      canWithdrawReopenRequest: false,
      canApproveReopenRequest: false,
      canDeclineReopenRequest: false,
      ...actions,
    },
    ...over,
  }) as unknown as IncidentReview;
const pending = (actions: Record<string, unknown>) =>
  reviewWith(actions, {
    pendingReopenRequestId: 'req-1',
    reopenRequests: [pendingRequest],
  } as unknown as Partial<IncidentReview>);

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ReopenRequestSlot incident={incident} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  post.mockReset().mockResolvedValue({});
  permissions = ['incident.read', 'incident.write'];
});

describe('the steps offered', () => {
  it('follow the review read, in a fixed order', () => {
    expect(reopenSteps(undefined)).toEqual([]);
    expect(
      reopenSteps(
        reviewWith({
          canRequestReopen: true,
          canApproveReopenRequest: true,
          canDeclineReopenRequest: true,
          canWithdrawReopenRequest: true,
        }),
      ),
    ).toEqual(['request', 'approve', 'decline', 'withdraw']);
  });

  it('show nothing on a report with no request and nothing this user may do', async () => {
    review = reviewWith({});
    const { container } = show();
    await new Promise((r) => setTimeout(r, 0));
    expect(container).toBeEmptyDOMElement();
  });
});

describe('the Sections menu (roadmap 1.23 D18)', () => {
  it('can go to the request: its heading takes the focus and is declared', async () => {
    review = pending({});
    show();
    const heading = await screen.findByRole('heading', { level: 2, name: /Request to reopen/ });
    expect(heading).toHaveAttribute('tabindex', '-1');
    expect(incidentSections.map((s) => s.id)).toContain(heading.id);
  });
});

describe('asking', () => {
  it('asks for the reason and sends it', async () => {
    review = reviewWith({ canRequestReopen: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Ask to reopen' }));
    await userEvent.type(screen.getByLabelText(/Why it should be reopened/), 'The victim’s address is wrong.');
    await userEvent.click(screen.getByRole('button', { name: 'Send request' }));

    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/reopen-request', {
      params: { path: { id: 'inc-1' } },
      body: { reason: 'The victim’s address is wrong.' },
    });
    expect(await screen.findByText(/Request sent/)).toBeInTheDocument();
  });

  it('sends nothing without a reason', async () => {
    review = reviewWith({ canRequestReopen: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Ask to reopen' }));
    await userEvent.click(screen.getByRole('button', { name: 'Send request' }));

    expect(await screen.findByText('Say why the report should be reopened.')).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();
  });

  it('lets the requester withdraw the request they read', async () => {
    review = pending({ canWithdrawReopenRequest: true });
    show();
    // The reason is shown in the note above the actions and in the history.
    expect(await screen.findAllByText(pendingRequest.reason)).toHaveLength(2);
    await userEvent.click(screen.getByRole('button', { name: 'Withdraw request' }));

    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/reopen-request/withdraw', {
      params: { path: { id: 'inc-1' } },
      body: { requestId: 'req-1', reason: null },
    });
  });
});

describe('deciding', () => {
  beforeEach(() => {
    permissions = ['incident.read', 'incident.write', 'incident.reopen'];
  });

  it('approves the request read, after a question whose confirm is not a second "Approve and reopen"', async () => {
    review = pending({ canApproveReopenRequest: true, canDeclineReopenRequest: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Approve and reopen' }));
    expect(screen.queryAllByRole('button', { name: 'Approve and reopen' })).toHaveLength(0);
    await userEvent.click(await screen.findByRole('button', { name: 'Reopen the report' }));

    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/reopen-request/approve', {
      params: { path: { id: 'inc-1' } },
      body: { requestId: 'req-1', reason: null },
    });
  });

  it('declines with the reason the requester will see', async () => {
    review = pending({ canApproveReopenRequest: true, canDeclineReopenRequest: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Decline request' }));
    await userEvent.click(screen.getByRole('button', { name: 'Decline' }));
    expect(await screen.findByText('Say why the report stays closed.')).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();

    await userEvent.type(screen.getByLabelText(/Why it stays closed/), 'Add a supplement instead.');
    await userEvent.click(screen.getByRole('button', { name: 'Decline' }));
    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/reopen-request/decline', {
      params: { path: { id: 'inc-1' } },
      body: { requestId: 'req-1', reason: 'Add a supplement instead.' },
    });
  });

  it('says why a decider is held back', async () => {
    review = pending({ cannotApproveReopenRequestReason: 'This incident is being edited by another user.' });
    show();
    expect(await screen.findByText('This incident is being edited by another user.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve and reopen' })).not.toBeInTheDocument();
  });
});

describe('the history', () => {
  it('says when a decline’s reason is not shown to this reader', async () => {
    review = reviewWith({}, {
      reopenRequests: [
        {
          ...pendingRequest,
          outcome: 'Declined',
          outcomeLabel: 'Declined',
          decidedByName: 'Sgt. Hale',
          decidedAtUtc: '2026-12-02T10:00:00Z',
          declineReasonHidden: true,
        },
      ],
    } as unknown as Partial<IncidentReview>);
    show();
    expect(await screen.findByText('Requests to reopen (1)')).toBeInTheDocument();
    expect(screen.getByText('Shown to the person who asked and to those who may reopen reports')).toBeInTheDocument();
  });
});
