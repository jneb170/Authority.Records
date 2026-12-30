// The review slot as the page shows it: Submit waits, with its reason beside it, while the readiness read lists what
// is missing; the approval's confirm button has a name of its own (not a second "Approve"). The reads are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { CurrentUser } from '../../../auth/session';
import type { Incident, IncidentReadiness, IncidentReview } from '../api';
import type { IncidentNibrs } from '../nibrs/api';
import { lists } from '../nibrs/testLists';
import { ReviewSlot } from './ReviewSlot';
import { findingCounts } from './ReviewChecks';

let review: IncidentReview;
let readiness: IncidentReadiness;
let nibrs: IncidentNibrs | 'fails' | Promise<IncidentNibrs>;
const nibrsRead = vi.fn();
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
vi.mock('../nibrs/api', async (original) => ({
  ...(await original<typeof import('../nibrs/api')>()),
  nibrsCodeListsQuery: () => ({ queryKey: ['nibrs-code-lists'], queryFn: () => lists }),
  incidentNibrsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'nibrs'],
    queryFn: () => {
      nibrsRead();
      return nibrs === 'fails'
        ? Promise.reject(new Error('down'))
        : nibrs instanceof Promise
          ? nibrs
          : Promise.resolve(nibrs);
    },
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

let incident = { id: 'inc-1', isDeleted: false } as Incident;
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

function show(onUse?: () => void, props: Partial<Parameters<typeof ReviewSlot>[0]> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <ReviewSlot incident={incident} {...(onUse ? { onUse } : {})} {...props} />
    </QueryClientProvider>,
  );
  return client;
}

const nibrsView = (errorCount: number, warningCount: number, offenses = 1) =>
  ({ errorCount, warningCount, offenses: Array.from({ length: offenses }, () => ({})) }) as unknown as IncidentNibrs;
const pending = (actions: Record<string, boolean>) =>
  baseReview(actions, { reviewStatus: 'Pending', reviewStatusLabel: 'Pending' });
const complete = { isComplete: true, missing: [] } as unknown as IncidentReadiness;

beforeEach(() => {
  post.mockReset().mockResolvedValue({});
  nibrsRead.mockReset();
  nibrs = nibrsView(0, 0);
  incident = { id: 'inc-1', isDeleted: false } as Incident;
});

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

  it.each(['Approve', 'Return to author'])(
    'tells the screen as %s opens its question, before it is sent',
    async (name) => {
      review = pending({ canApprove: true, canReturn: true });
      readiness = complete;
      const onUse = vi.fn();
      show(onUse);
      const button = await screen.findByRole('button', { name });
      expect(onUse).not.toHaveBeenCalled();
      await userEvent.click(button);
      expect(onUse).toHaveBeenCalledOnce();
      expect(post).not.toHaveBeenCalled();
    },
  );
});

it('tells the screen when a list in it is opened, and not when it is closed', async () => {
  review = baseReview(
    {},
    {
      amendments: [
        {
          amendmentId: 'a-1',
          startedAtUtc: '2026-12-24T10:00:00Z',
          reason: 'A typo',
          endedAtUtc: null,
          firstChangedAtUtc: null,
          isOpen: false,
          userId: 'u',
          userName: null,
        },
      ],
    },
  );
  readiness = complete;
  const onUse = vi.fn();
  show(onUse);
  const summary = await screen.findByText('Amendments after approval (1)');
  const list = summary.closest('details') as HTMLDetailsElement;
  list.open = true;
  fireEvent(list, new Event('toggle'));
  expect(onUse).toHaveBeenCalledOnce();
  list.open = false;
  fireEvent(list, new Event('toggle'));
  expect(onUse).toHaveBeenCalledOnce();
});

describe("the reviewer's checks (usability item 11)", () => {
  const checks = () => screen.findByRole('region', { name: 'Before you decide' });

  it('says the report holds what the agency requires, and the NIBRS counts, beside Approve and Return', async () => {
    review = pending({ canApprove: true, canReturn: true });
    readiness = complete;
    nibrs = nibrsView(2, 1);
    show();
    const region = await checks();
    expect(within(region).getByText('Everything your agency requires is on the report.')).toBeInTheDocument();
    expect(await within(region).findByText('2 errors and 1 warning')).toBeInTheDocument();
    expect(region).toHaveTextContent('Approving records the errors with the approval.');
    expect(within(region).getByRole('link', { name: 'Read the findings' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Return to author' })).toBeEnabled();
  });

  it('links each missing item to its field, and says a draft cannot be approved without it', async () => {
    incident = { id: 'inc-1', isDeleted: false, status: 'Draft' } as Incident;
    review = pending({ canApprove: true, canReturn: true });
    readiness = { isComplete: false, missing: ['Narrative', 'Location'] } as IncidentReadiness;
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <ReviewSlot incident={incident} readinessTargets={{ Narrative: ['sec-narratives'], Location: [] }} />
      </QueryClientProvider>,
    );
    const region = await checks();
    expect(within(region).getByRole('link', { name: 'a narrative' })).toHaveAttribute('href', '#sec-narratives');
    // No field on the screen supplies it: text, not a link that goes nowhere.
    expect(within(region).queryByRole('link', { name: 'a location' })).not.toBeInTheDocument();
    expect(region).toHaveTextContent(
      'Missing, though your agency requires it: a narrative and a location. Approving is refused until it is added',
    );
    expect(await within(region).findByText('The NIBRS check finds nothing to fix.')).toBeInTheDocument();
  });

  it('says nothing of approving to a reviewer who may only return it, and warnings alone are not errors', async () => {
    incident = { id: 'inc-1', isDeleted: false, status: 'Draft' } as Incident;
    review = pending({ canReturn: true });
    readiness = { isComplete: false, missing: ['Narrative'] } as IncidentReadiness;
    nibrs = nibrsView(0, 3);
    show();
    const region = await checks();
    expect(await within(region).findByText('3 warnings')).toBeInTheDocument();
    expect(region).not.toHaveTextContent('Approving');
  });

  it('says nothing of approving with errors to a reviewer who may only return it (Block)', async () => {
    review = pending({ canReturn: true });
    readiness = complete;
    nibrs = nibrsView(2, 0);
    show();
    const region = await checks();
    expect(within(region).getByText('2 errors')).toBeInTheDocument();
    expect(region).not.toHaveTextContent('Approving');
  });

  it('does not say approving is refused on an open report, which approving does not open', async () => {
    incident = { id: 'inc-1', isDeleted: false, status: 'Open' } as Incident;
    review = pending({ canApprove: true, canReturn: true });
    readiness = { isComplete: false, missing: ['Narrative'] } as IncidentReadiness;
    show();
    const region = await checks();
    expect(region).toHaveTextContent('Missing, though your agency requires it: a narrative.');
    expect(region).not.toHaveTextContent('refused');
  });

  it('shows the checks and the actions together, once the NIBRS view has answered', async () => {
    review = pending({ canApprove: true, canReturn: true });
    readiness = complete;
    let answer: (view: IncidentNibrs) => void = () => undefined;
    nibrs = new Promise<IncidentNibrs>((resolve) => (answer = resolve));
    show();
    await waitFor(() => expect(nibrsRead).toHaveBeenCalled());
    expect(screen.getByRole('heading', { name: /Supervisor review/ })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Before you decide' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    answer(nibrsView(1, 0));
    const region = await checks();
    expect(within(region).getByText('Everything your agency requires is on the report.')).toBeInTheDocument();
    expect(within(region).getByText('1 error')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled();
  });

  it('says when the report has no Group A offense to check', async () => {
    review = pending({ canApprove: true });
    readiness = complete;
    nibrs = nibrsView(0, 0, 0);
    show();
    expect(
      await within(await checks()).findByText('The NIBRS check has no Group A offense to check.'),
    ).toBeInTheDocument();
  });

  it('gives the counts when there is no Group A offense but the check finds something', async () => {
    review = pending({ canApprove: true });
    readiness = complete;
    nibrs = nibrsView(1, 0, 0);
    show();
    const region = await checks();
    expect(await within(region).findByText('1 error')).toBeInTheDocument();
    expect(within(region).queryByText(/no Group A offense/)).not.toBeInTheDocument();
  });

  it('leaves the NIBRS line out when its read fails, and keeps the rest', async () => {
    review = pending({ canApprove: true });
    readiness = complete;
    nibrs = 'fails';
    const client = show();
    const region = await checks();
    await waitFor(() => expect(client.getQueryState(['incidents', 'detail', 'inc-1', 'nibrs'])?.status).toBe('error'));
    expect(within(region).getByText('Everything your agency requires is on the report.')).toBeInTheDocument();
    expect(within(region).queryByText(/NIBRS/)).not.toBeInTheDocument();
  });

  it('is not shown, nor the NIBRS view read, to someone who is not deciding the report', async () => {
    review = pending({ canWithdraw: true });
    readiness = complete;
    show();
    expect(await screen.findByRole('button', { name: 'Withdraw submission' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Before you decide' })).not.toBeInTheDocument();
    expect(nibrsRead).not.toHaveBeenCalled();
  });

  it('is not shown to an author about to submit', async () => {
    review = baseReview({ canSubmit: true });
    readiness = complete;
    show();
    expect(await screen.findByRole('button', { name: 'Submit for review' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Before you decide' })).not.toBeInTheDocument();
    expect(nibrsRead).not.toHaveBeenCalled();
  });
});

describe('findingCounts', () => {
  it('names errors before warnings, singular and plural', () => {
    expect(findingCounts(1, 0)).toBe('1 error');
    expect(findingCounts(0, 1)).toBe('1 warning');
    expect(findingCounts(2, 3)).toBe('2 errors and 3 warnings');
    expect(findingCounts(0, 0)).toBe('');
  });
});

describe('answers filled in for the state report (4.13, entry by type, E14)', () => {
  const filledIn = (over: object = {}) =>
    ({
      ...nibrsView(0, 0),
      offenses: [{ id: 'o1', offenseCode: '13A', details: { attemptedCompleted: 'A', locationType: '20' } }],
      victims: [],
      offenders: [],
      filledAnswers: { answers: [{ answer: '7', entryId: 'o1', kind: 'FromEntries' }], ...over },
    }) as unknown as IncidentNibrs;
  const checked = { checkedOnUtc: '2026-12-29T20:05:00Z', checkedBy: 'Ana Rivera', checkedAs: 'Submitted' };
  /** The NIBRS part is on the page and reads the view; this slot takes it from there. */
  const showDraft = (props: Parameters<typeof show>[1] = {}) => {
    incident = { id: 'inc-1', isDeleted: false, status: 'Draft' } as Incident;
    readiness = complete;
    const client = show(undefined, props);
    everythingRead(client);
    return client;
  };
  /** Both reads the list is made from, so it is drawn at once where it is due: a test that it is absent then says so. */
  const everythingRead = (client: QueryClient) => {
    client.setQueryData(['nibrs-code-lists'], lists);
    nibrs = filledIn();
    client.setQueryData(['incidents', 'detail', 'inc-1', 'nibrs'], nibrs);
  };

  it.each([
    ['submit', { canSubmit: true }],
    ['approve their own report', { canSubmit: true, canApproveNow: true }],
  ])('are listed beside the button for whoever may %s, since pressing it is the check', async (_, actions) => {
    review = baseReview(actions);
    showDraft();
    const list = await screen.findByText(/Filled in for you for the state report/);
    expect(list).toHaveTextContent('attempted. Submitting the report records that you checked them.');
  });

  it('are listed at a submit past Draft too, which records the check anew', async () => {
    review = { ...baseReview({ canSubmit: true }), reviewStatus: 'Reopened', reviewStatusLabel: 'Reopened' };
    incident = { id: 'inc-1', isDeleted: false, status: 'Open' } as Incident;
    readiness = complete;
    const client = show();
    client.setQueryData(['incidents', 'detail', 'inc-1', 'nibrs'], filledIn(checked));
    expect(await screen.findByText(/Filled in for you for the state report/)).toHaveTextContent(
      'attempted. Submitting the report records that you checked them.',
    );
  });

  it('are not listed while the report is being edited, nor to somebody who may not submit it', async () => {
    review = baseReview({ canSubmit: true });
    showDraft({ hold: 'editing' });
    await screen.findByText(/Not submitted/);
    expect(screen.queryByText(/Filled in for you/)).not.toBeInTheDocument();
    cleanup();
    review = baseReview({});
    showDraft();
    await screen.findByText(/Not submitted/);
    expect(screen.queryByText(/Filled in for you/)).not.toBeInTheDocument();
  });

  it('are named to the reviewer before they decide, with who sent the report in', async () => {
    review = pending({ canApprove: true, canReturn: true });
    readiness = complete;
    nibrs = filledIn(checked);
    show(undefined, { zone: 'America/Chicago', clock: '24h' }).setQueryData(['nibrs-code-lists'], lists);
    const line = await screen.findByText(/Some answers of the state report were/);
    expect(line).toHaveTextContent(
      'Some answers of the state report were filled in from the type, submitted by Ana Rivera, Dec 29, 2026, 14:05 CST. Read them',
    );
    expect(within(line).getByRole('link', { name: 'Read them' })).toHaveAttribute('href', '#sec-nibrs');
    expect(screen.queryByText(/Filled in for you/)).not.toBeInTheDocument();
  });

  it('are not said to be checked where one changed after the press: the submit waits for another', async () => {
    review = baseReview({ canSubmit: true });
    let followed: () => void = () => undefined;
    const client = showDraft({ settled: () => new Promise<void>((resolve) => (followed = resolve)) });
    await screen.findByText(/Filled in for you/);
    await userEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    const now = filledIn();
    (now.offenses[0] as { details: object }).details = { attemptedCompleted: 'C', locationType: '20' };
    nibrs = now;
    client.setQueryData(['incidents', 'detail', 'inc-1', 'nibrs'], now);
    followed();
    const said = await screen.findByText(
      'Not submitted: an answer filled in for the state report has changed since it was listed here. Check it, then submit the report.',
    );
    await waitFor(() => expect(said.closest('[tabindex="-1"]')).toHaveFocus());
    expect(post).not.toHaveBeenCalled();

    // Pressed again, the list says what it is now.
    expect(screen.getByText(/Filled in for you/)).toHaveTextContent('completed. Submitting');
    await userEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    followed();
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(screen.queryByText(/^Not submitted: an answer/)).not.toBeInTheDocument();
  });

  it('are not said to be checked by a submit pressed before the page could list them', async () => {
    review = baseReview({ canSubmit: true });
    incident = { id: 'inc-1', isDeleted: false, status: 'Draft' } as Incident;
    readiness = complete;
    let answered: (view: IncidentNibrs) => void = () => undefined;
    nibrs = new Promise<IncidentNibrs>((resolve) => (answered = resolve));
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    expect(screen.queryByText(/Filled in for you/)).not.toBeInTheDocument();
    answered(filledIn());
    const said = await screen.findByText(
      'Not submitted: the answers filled in for the state report were not on the page yet. Check them, then submit the report.',
    );
    await waitFor(() => expect(said.closest('[tabindex="-1"]')).toHaveFocus());
    expect(post).not.toHaveBeenCalled();

    // Now they are listed, and the next press is the check.
    expect(await screen.findByText(/Filled in for you/)).toHaveTextContent('attempted. Submitting');
    await userEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
  });

  it('hold no submit of a report that has none, whether or not the page had read that yet', async () => {
    review = baseReview({ canSubmit: true });
    incident = { id: 'inc-1', isDeleted: false, status: 'Draft' } as Incident;
    readiness = complete;
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(screen.queryByText(/^Not submitted:/)).not.toBeInTheDocument();
  });

  it('hold a submit while they cannot be read, and the page says it did not go through', async () => {
    review = baseReview({ canSubmit: true });
    incident = { id: 'inc-1', isDeleted: false, status: 'Draft' } as Incident;
    readiness = complete;
    nibrs = 'fails';
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not complete the review step');
    expect(post).not.toHaveBeenCalled();
  });

  it('are those listed at the press of "Approve my report", not at the answer to its question', async () => {
    review = baseReview({ canSubmit: true, canApproveNow: true });
    const client = showDraft();
    await screen.findByText(/Filled in for you/);
    await userEvent.click(screen.getByRole('button', { name: 'Approve my report' }));
    const question = await screen.findByRole('alertdialog');
    // The follow of the last save answers while the question covers the list.
    const now = filledIn();
    (now.offenses[0] as { details: object }).details = { attemptedCompleted: 'C', locationType: '20' };
    nibrs = now;
    client.setQueryData(['incidents', 'detail', 'inc-1', 'nibrs'], now);
    await userEvent.click(within(question).getByRole('button', { name: 'Confirm approval' }));
    // By the name of what was pressed: "Submit for review" stands beside it, and does something else.
    expect(
      await screen.findByText(
        'Not approved: an answer filled in for the state report has changed since it was listed here. Check it, then approve the report.',
      ),
    ).toBeVisible();
    expect(post).not.toHaveBeenCalled();
  });

  it('are read again at the press: one changed elsewhere, which this page has not heard of, holds the submit', async () => {
    review = baseReview({ canSubmit: true });
    showDraft();
    expect(await screen.findByText(/Filled in for you/)).toHaveTextContent('attempted. Submitting');
    // Another tab, or somebody else: nothing tells this page.
    const now = filledIn();
    (now.offenses[0] as { details: object }).details = { attemptedCompleted: 'C', locationType: '20' };
    nibrs = now;
    await userEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    expect(await screen.findByText(/^Not submitted: an answer filled in/)).toBeVisible();
    expect(post).not.toHaveBeenCalled();
    expect(screen.getByText(/Filled in for you/)).toHaveTextContent('completed. Submitting');
    await userEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
  });

  it('hold a submit where reading them again fails, though the page still lists what it read before', async () => {
    review = baseReview({ canSubmit: true });
    showDraft();
    await screen.findByText(/Filled in for you/);
    nibrs = 'fails';
    await userEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not complete the review step');
    expect(post).not.toHaveBeenCalled();
  });

  it('are in step before the report freezes: a submit waits for the ones still following a save', async () => {
    review = baseReview({ canSubmit: true });
    let followed: () => void = () => undefined;
    showDraft({ settled: () => new Promise<void>((resolve) => (followed = resolve)) });
    await userEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    await Promise.resolve();
    expect(post).not.toHaveBeenCalled();
    followed();
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
  });
});
