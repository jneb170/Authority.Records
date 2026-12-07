// A supplement's review on the case page (1.1 PR 6b): the steps the review read allows, the reason one is withheld,
// what each step sends, the returned comments and the history. The reads and the routes are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { SupplementReview } from './api';
import {
  showsSupplementReview,
  supplementSteps,
  supplementWithheldReason,
  SupplementReviewPanel,
} from './SupplementReview';

let review: SupplementReview;
let readError: unknown;
// While set, the review read gets no answer: what the panel shows then comes from the step's own answer.
let holdReads = false;
const reads = vi.fn();
let permissions: string[];
const post = vi.fn();
const sent: { url: string; init: { params?: unknown; body?: unknown } }[] = [];

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  supplementReviewQuery: (incidentId: string, narrativeId: string) => ({
    queryKey: ['incidents', 'detail', incidentId, 'narratives', narrativeId, 'review'],
    queryFn: () => {
      reads();
      if (holdReads) return new Promise<never>(() => undefined);
      return readError ? Promise.reject(readError) : Promise.resolve(review);
    },
    retry: false,
  }),
}));
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: {
    POST: (url: string, init: { params?: unknown; body?: unknown }) => {
      sent.push({ url, init });
      return post(url, init);
    },
  },
  // As the real one: the answer's data, undefined for a 204.
  unwrap: async (f: () => Promise<{ data?: unknown }>) => (await f()).data,
}));

const actions = (over: Partial<SupplementReview['actions']> = {}): SupplementReview['actions'] => ({
  canSubmit: false,
  cannotSubmitReason: null,
  canWithdraw: false,
  canApprove: false,
  cannotApproveReason: null,
  canReturn: false,
  cannotReturnReason: null,
  isAuthor: false,
  ...over,
});

const entry = (over: Partial<SupplementReview['history'][number]> = {}): SupplementReview['history'][number] => ({
  reviewId: 'rev-1',
  submittedByUserId: 'writer',
  submittedByName: 'Officer Writer',
  submittedAtUtc: '2026-12-01T15:00:00',
  outcome: 'Pending',
  outcomeLabel: 'Pending',
  decidedByUserId: null,
  decidedByName: null,
  decidedAtUtc: null,
  isSelfApproval: false,
  comments: null,
  commentsHidden: false,
  ...over,
});

const make = (over: Partial<SupplementReview> = {}): SupplementReview => ({
  incidentId: 'inc-1',
  narrativeId: 'n-1',
  reviewStatus: 'NotSubmitted',
  reviewStatusLabel: 'Not submitted',
  approvedAtUtc: null,
  approvedByUserId: null,
  approvedByName: null,
  approvalWasSelf: false,
  pendingReviewId: null,
  history: [],
  actions: actions(),
  ...over,
});

const pendingReview = (a: Partial<SupplementReview['actions']> = {}) =>
  make({
    reviewStatus: 'Pending',
    reviewStatusLabel: 'Waiting for review',
    pendingReviewId: 'rev-1',
    history: [entry()],
    actions: actions(a),
  });

function show(editing = false) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const rendered = render(
    <QueryClientProvider client={client}>
      <SupplementReviewPanel
        incidentId="inc-1"
        narrative={{ id: 'n-1', title: 'Follow-up supplement', recordNumber: 12 }}
        zone="America/Chicago"
        clock="24h"
        editing={editing}
      />
    </QueryClientProvider>,
  );
  return { ...rendered, client };
}

beforeEach(() => {
  readError = undefined;
  permissions = ['records.write', 'incident.approve'];
  sent.length = 0;
  reads.mockReset();
  holdReads = false;
  // A 204 by default: a role that may take the step but not read the report; the review is read again.
  post.mockReset().mockResolvedValue({ data: undefined, response: { ok: true } });
});

describe('which supplements carry a review', () => {
  it('is a supplement the agency reviews, never the report or a supplement it does not', () => {
    expect(showsSupplementReview({ isSupplement: true, supplementReviewStatus: 'NotSubmitted' })).toBe(true);
    expect(showsSupplementReview({ isSupplement: true, supplementReviewStatus: 'NotRequired' })).toBe(false);
    expect(showsSupplementReview({ isSupplement: true, supplementReviewStatus: null })).toBe(false);
    expect(showsSupplementReview({ isSupplement: false, supplementReviewStatus: null })).toBe(false);
  });
});

describe('the steps and the reasons', () => {
  it('offers each step the review read allows, in order', () => {
    expect(supplementSteps(undefined)).toEqual([]);
    expect(
      supplementSteps(
        make({ actions: actions({ canSubmit: true, canApprove: true, canReturn: true, canWithdraw: true }) }),
      ),
    ).toEqual(['submit', 'approve', 'return', 'withdraw']);
  });

  it('gives the reason Approve is withheld only to someone who may approve, on a supplement waiting', () => {
    const r = pendingReview({
      cannotApproveReason: 'You wrote or changed this supplement, so someone else must approve it.',
    });
    expect(supplementWithheldReason(r, true, true)).toMatch(/someone else must approve/);
    expect(supplementWithheldReason(r, false, true)).toBeUndefined();
    expect(supplementWithheldReason({ ...r, actions: { ...r.actions, canApprove: true } }, true, true)).toBeUndefined();
  });

  it('gives the reason Return is withheld to an author who may approve their own supplement (#499)', () => {
    const r = pendingReview({
      canApprove: true,
      canReturn: false,
      cannotReturnReason: 'You wrote or changed this supplement. Withdraw it instead.',
    });
    expect(supplementWithheldReason(r, true, true)).toMatch(/Withdraw it instead/);
    expect(supplementWithheldReason(r, false, true)).toBeUndefined();
  });

  it('gives the reason Submit is withheld only to a writer, on a supplement that could be submitted', () => {
    const r = make({ actions: actions({ cannotSubmitReason: 'Only the supplement’s author can submit it.' }) });
    expect(supplementWithheldReason(r, false, true)).toMatch(/Only the supplement/);
    expect(supplementWithheldReason(r, true, false)).toBeUndefined();
    const approved = make({ reviewStatus: 'Approved', actions: actions({ cannotSubmitReason: 'Approved' }) });
    expect(supplementWithheldReason(approved, true, true)).toBeUndefined();
  });
});

describe('the panel', () => {
  it('submits the supplement and says it is held until decided', async () => {
    review = make({ actions: actions({ canSubmit: true }) });
    show();
    const group = await screen.findByRole('group', { name: 'Review actions for Follow-up supplement' });
    await userEvent.click(within(group).getByRole('button', { name: 'Submit supplement for review' }));
    expect(await screen.findByText(/Supplement submitted for review/)).toBeInTheDocument();
    expect(sent[0]?.url).toBe('/api/v1/incidents/{id}/supplements/{narrativeId}/review/submit');
    expect(sent[0]?.init.params).toEqual({ path: { id: 'inc-1', narrativeId: 'n-1' } });
  });

  it('offers no Submit while a narrative is being edited on the page, as the classic page', async () => {
    review = make({ actions: actions({ canSubmit: true, canWithdraw: true }) });
    show(true);
    const group = await screen.findByRole('group', { name: 'Review actions for Follow-up supplement' });
    expect(within(group).queryByRole('button', { name: 'Submit supplement for review' })).not.toBeInTheDocument();
    expect(within(group).getByRole('button', { name: 'Withdraw submission' })).toBeInTheDocument();
    expect(screen.getByText(/Save or cancel the narrative being edited/)).toBeInTheDocument();
  });

  it('approves the pending submission after a question, naming it', async () => {
    review = pendingReview({ canApprove: true, canReturn: true });
    show();
    expect(await screen.findByText(/Submitted .* by Officer Writer\. Its text cannot change/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Approve supplement' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Approve this supplement?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Confirm approval' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.url).toBe('/api/v1/incidents/{id}/supplements/{narrativeId}/review/approve');
    expect(sent[0]?.init.body).toEqual({ reviewId: 'rev-1', note: null });
    expect(await screen.findByText(/Supplement approved/)).toBeInTheDocument();
  });

  it('asks an author approving their own supplement whether it is a self-approval', async () => {
    review = pendingReview({ canApprove: true, isAuthor: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Approve supplement' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Approve your own supplement?' });
    expect(within(dialog).getByText(/recorded as a self-approval/)).toBeInTheDocument();
  });

  it('returns it only with comments, sent with the pending submission', async () => {
    review = pendingReview({ canReturn: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Return supplement' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Return this supplement?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Return' }));
    expect(await within(dialog).findByText('Say what the author must fix.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    await userEvent.type(
      within(dialog).getByRole('textbox', { name: /What must be fixed/ }),
      'Add the time of the call',
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Return' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.url).toBe('/api/v1/incidents/{id}/supplements/{narrativeId}/review/return');
    expect(sent[0]?.init.body).toEqual({ reviewId: 'rev-1', comments: 'Add the time of the call' });
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(screen.getByText(/Supplement returned to its writer/)).toBeInTheDocument();
  });

  it('keeps the dialog and the comments when the return gets no answer', async () => {
    review = pendingReview({ canReturn: true });
    post.mockRejectedValue(new ApiProblem(503, { status: 503, title: 'Service unavailable' }));
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Return supplement' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Return this supplement?' });
    const field = within(dialog).getByRole('textbox', { name: /What must be fixed/ });
    await userEvent.type(field, 'Add the time of the call');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Return' }));
    expect(await within(dialog).findByText(/Could not return the supplement/)).toBeInTheDocument();
    expect(field).toHaveValue('Add the time of the call');
  });

  it('withdraws the pending submission', async () => {
    review = pendingReview({ canWithdraw: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Withdraw submission' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.url).toBe('/api/v1/incidents/{id}/supplements/{narrativeId}/review/withdraw');
    expect(sent[0]?.init.body).toEqual({ reviewId: 'rev-1', note: null });
  });

  it('shows a refusal as the server words it', async () => {
    review = pendingReview({ canApprove: true });
    post.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'supplement.review.stale',
        detail: 'This supplement was submitted again since you opened it. Reload it and review the current submission.',
      }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Approve supplement' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Confirm approval' }));
    expect(await screen.findByText(/submitted again since you opened it/)).toBeInTheDocument();
  });

  it('says why Approve is withheld from a reviewer who wrote it, and offers no step', async () => {
    review = pendingReview({
      cannotApproveReason: 'You wrote or changed this supplement, so someone else must approve it.',
    });
    show();
    expect(await screen.findByText(/someone else must approve it/)).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: /Review actions/ })).toBeNull();
  });

  it('shows the returned comments, and a history whose hidden comments say who sees them', async () => {
    permissions = ['records.write'];
    review = make({
      reviewStatus: 'Returned',
      reviewStatusLabel: 'Returned',
      history: [
        entry({
          reviewId: 'rev-2',
          outcome: 'Returned',
          outcomeLabel: 'Returned',
          decidedByName: 'Sgt. Reviewer',
          decidedAtUtc: '2026-12-02T15:00:00',
          comments: 'Add the time of the call',
        }),
        entry({ reviewId: 'rev-1', outcome: 'Returned', outcomeLabel: 'Returned', commentsHidden: true }),
      ],
    });
    show();
    expect(await screen.findByText(/Returned by Sgt\. Reviewer on/)).toBeInTheDocument();
    expect(screen.getAllByText('Add the time of the call')).toHaveLength(2);
    expect(screen.getByText('Review history (2)')).toBeInTheDocument();
    expect(screen.getByText("Shown to the supplement's authors and reviewers")).toBeInTheDocument();
  });

  it('says an approval by its author was a self-approval', async () => {
    review = make({
      reviewStatus: 'Approved',
      reviewStatusLabel: 'Approved',
      approvedAtUtc: '2026-12-02T15:00:00',
      approvedByName: 'Officer Writer',
      approvalWasSelf: true,
    });
    show();
    expect(
      await screen.findByRole('heading', { name: /Supplement review: Approved \(self-approved\)/ }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(/by its author, as this agency allows\. A correction is a new supplement\./),
    ).toBeInTheDocument();
  });

  it('says the review could not be read, rather than show none', async () => {
    readError = new ApiProblem(502, { status: 502 });
    show();
    expect(await screen.findByText(/Could not load this supplement's review/)).toBeInTheDocument();
  });

  it('has no accessibility violations with its steps, a return and the history open', async () => {
    review = make({
      reviewStatus: 'Pending',
      reviewStatusLabel: 'Waiting for review',
      pendingReviewId: 'rev-2',
      history: [
        entry({ reviewId: 'rev-2' }),
        entry({ reviewId: 'rev-1', outcome: 'Returned', outcomeLabel: 'Returned', comments: 'Add the time' }),
      ],
      actions: actions({ canApprove: true, canReturn: true, canWithdraw: true }),
    });
    const { container } = show();
    await screen.findByRole('group', { name: /Review actions/ });
    await userEvent.click(screen.getByText('Review history (2)'));
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows the review the step answers with, before any read follows', async () => {
    review = make({ actions: actions({ canSubmit: true }) });
    post.mockImplementation(async () => {
      // The read after the step never answers, and would still say Not submitted: only the answer moves the panel on.
      holdReads = true;
      return { data: pendingReview({ canWithdraw: true }), response: { ok: true } };
    });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Submit supplement for review' }));
    expect(await screen.findByRole('button', { name: 'Withdraw submission' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Submit supplement for review' })).toBeNull();
  });

  it('reads the review again after a step answered with no review (204)', async () => {
    review = pendingReview({ canWithdraw: true });
    show();
    await screen.findByRole('button', { name: 'Withdraw submission' });
    const before = reads.mock.calls.length;
    post.mockImplementation(async () => {
      review = make({ actions: actions({ canSubmit: true }) });
      return { data: undefined, response: { ok: true } };
    });
    await userEvent.click(screen.getByRole('button', { name: 'Withdraw submission' }));
    expect(await screen.findByRole('button', { name: 'Submit supplement for review' })).toBeInTheDocument();
    expect(reads.mock.calls.length).toBeGreaterThan(before);
  });

  it('closes the Return dialog when the submission was decided meanwhile, says why and reads the review again', async () => {
    review = pendingReview({ canReturn: true });
    const { client } = show();
    await userEvent.click(await screen.findByRole('button', { name: 'Return supplement' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Return this supplement?' });
    // Another reviewer approved it while the dialog was open, and the review was read again.
    review = make({ reviewStatus: 'Approved', reviewStatusLabel: 'Approved' });
    await client.invalidateQueries();
    await waitFor(() =>
      expect(screen.getByRole('heading', { name: /Supplement review: Approved/, hidden: true })).toBeInTheDocument(),
    );
    const before = reads.mock.calls.length;
    post.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'supplement.review.not-pending',
        detail: "This supplement isn't waiting for review.",
      }),
    );
    await userEvent.type(within(dialog).getByRole('textbox', { name: /What must be fixed/ }), 'Add the time');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Return' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    // It named the submission it was opened on, not the newer read's none.
    expect(sent[0]?.init.body).toEqual({ reviewId: 'rev-1', comments: 'Add the time' });
    expect(screen.getByText(/isn't waiting for review/)).toBeInTheDocument();
    expect(reads.mock.calls.length).toBeGreaterThan(before);
    expect(screen.queryByRole('button', { name: 'Return supplement' })).toBeNull();
  });

  it('names the submission the dialog was opened on, even after the review is read again', async () => {
    review = pendingReview({ canApprove: true });
    const { client } = show();
    await userEvent.click(await screen.findByRole('button', { name: 'Approve supplement' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Approve this supplement?' });
    // Another reviewer decided it meanwhile: the read no longer has a pending submission.
    review = make({ reviewStatus: 'Returned', reviewStatusLabel: 'Returned' });
    await client.invalidateQueries();
    await waitFor(() =>
      expect(screen.getByRole('heading', { name: /Supplement review: Returned/, hidden: true })).toBeInTheDocument(),
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Confirm approval' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.init.body).toEqual({ reviewId: 'rev-1', note: null });
  });

  it('says why Submit is withheld from a writer who may not submit it', async () => {
    permissions = ['records.write'];
    review = make({
      actions: actions({
        cannotSubmitReason: "Only the supplement's author, someone who changed it, or a supervisor can submit it.",
      }),
    });
    show();
    expect(await screen.findByText(/Only the supplement's author, someone who changed it/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Submit supplement for review' })).toBeNull();
  });

  it('names each review region by its supplement, so two in the same state differ', async () => {
    review = make({ actions: actions({ canSubmit: true }) });
    show();
    expect(
      await screen.findByRole('region', { name: 'Supplement review: Follow-up supplement (no. 12)' }),
    ).toBeInTheDocument();
  });
});
