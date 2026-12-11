// The case's steps with the API replaced: which form opens and with what, the request each sends (asking or doing,
// by the user's role and the agency's setting), errors on their fields, the request an approval names, and the
// choices a Close offers, with the exceptional clearance it carries (moved from the classic page's
// CaseClosureChoicesTests, classic retirement B17).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { CaseClosureRequest, CaseDetail } from './api';
import type { IncidentState } from './caseActions';
import { closeChoices } from './caseCodes';
import { lists } from '../incidents/nibrs/testLists';
import { caseDetail } from './fixtures';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
}));

const sent: { route: string; caseId: string; body?: unknown }[] = [];
let answer: CaseDetail | undefined | Error;
// When set, a send waits for it before it answers.
let hold: Promise<void> | undefined;
const route = (name: string) => async (caseId: string, body?: unknown) => {
  sent.push({ route: name, caseId, body });
  await hold;
  return answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer);
};
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  caseStepRoutes: Object.fromEntries(
    [
      'assign',
      'unassign',
      'status',
      'suspend',
      'requestSuspension',
      'close',
      'requestClosure',
      'approve',
      'returnRequest',
      'withdraw',
      'reopen',
      'screenIn',
      'screenOut',
    ].map((n) => [n, route(n)]),
  ),
  assigneesQuery: {
    queryKey: ['cases', 'assignees'],
    queryFn: () =>
      Promise.resolve([
        { userId: 'inv', displayName: 'Dana Whitfield', role: 'Investigator' },
        { userId: 'me', displayName: 'Me Myself', role: 'You' },
      ]),
  },
  caseloadQuery: { queryKey: ['cases', 'caseload'], queryFn: () => Promise.resolve([]) },
  unitsQuery: { queryKey: ['units', 'active'], queryFn: () => Promise.resolve([]) },
}));
// The exceptional clearance's reasons and conditions, as GET /nibrs/code-lists answers (a small copy); while
// `codeListsHeld`, the answer never comes.
let codeListsHeld = false;
vi.mock('../incidents/nibrs/api', async (original) => ({
  ...(await original<typeof import('../incidents/nibrs/api')>()),
  nibrsCodeListsQuery: () => ({
    queryKey: ['nibrs-code-lists'],
    queryFn: async () => {
      if (codeListsHeld) await new Promise(() => {});
      return (await import('../incidents/nibrs/testLists')).lists;
    },
  }),
}));

const { CaseSteps, initialValues, stepSpec } = await import('./CaseSteps');

const who = (...permissions: string[]) => ({ userId: 'me', permissions }) as unknown as CurrentUser;
const supervisor = who('case.read', 'case.work', 'case.supervise');
const investigator = who('case.read', 'case.work');

function mount(detail: CaseDetail, user: CurrentUser, incident?: IncidentState) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <CaseSteps
        detail={detail}
        user={user}
        ctx={{ zone: 'America/Chicago', modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } }}
        incident={incident}
      />
    </QueryClientProvider>,
  );
  const show = (next: CaseDetail) =>
    view.rerender(
      <QueryClientProvider client={client}>
        <CaseSteps
          detail={next}
          user={user}
          ctx={{ zone: 'America/Chicago', modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } }}
          incident={incident}
        />
      </QueryClientProvider>,
    );
  return { ...view, client, show, u: userEvent.setup() };
}

const active = (primary: string, over: Partial<CaseDetail> = {}) =>
  caseDetail(over, { status: 'Active', primaryInvestigatorUserId: primary });

const pending = (over: Partial<CaseClosureRequest> = {}) =>
  ({
    id: 'r1',
    kind: 'Close',
    disposition: 'Unfounded',
    dispositionLabel: 'Unfounded',
    reason: 'No crime.',
    requestedByUserId: 'inv',
    requestedByName: 'Dana Whitfield',
    requestedAtUtc: '2026-11-26T10:00:00',
    outcome: 'Pending',
    ...over,
  }) as CaseClosureRequest;

beforeEach(() => {
  sent.length = 0;
  answer = undefined;
  hold = undefined;
  codeListsHeld = false;
});

describe('the case steps', () => {
  it("asks a supervisor to approve when they work the case themselves, and says it's sent for approval", async () => {
    const { u } = mount(active('me'), supervisor);
    await u.click(screen.getByRole('button', { name: 'Ask to close' }));
    expect(screen.getByRole('button', { name: /Disposition/ })).toHaveFocus();
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    await u.click(screen.getByRole('option', { name: 'Unfounded' }));
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'No offense occurred.');
    await u.click(screen.getByRole('button', { name: 'Send for approval' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({
      route: 'requestClosure',
      caseId: 'c1',
      body: { disposition: 'Unfounded', reason: 'No offense occurred.' },
    });
    expect(await screen.findByText(/Closure sent for approval/)).toBeInTheDocument();
  });

  it('closes in one step for a supervisor who does not work the case', async () => {
    const { u } = mount(active('inv'), supervisor);
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    expect(screen.getByRole('heading', { name: 'Close case' })).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    await u.click(screen.getByRole('option', { name: 'Prosecution declined' }));
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'DA declined.');
    await u.click(within(screen.getByRole('form', { name: 'Close case' })).getByRole('button', { name: 'Close case' }));
    await waitFor(() => expect(sent[0]?.route).toBe('close'));
  });

  it('checks what the server would refuse empty before sending, and lists it in the summary', async () => {
    const { u, container } = mount(active('inv'), supervisor);
    await u.click(screen.getByRole('button', { name: 'Return to queue' }));
    await u.click(
      within(screen.getByRole('form', { name: 'Return to queue' })).getByRole('button', { name: 'Return to queue' }),
    );
    expect(sent).toHaveLength(0);
    expect(await screen.findByRole('alert')).toHaveTextContent('Say why the case is being returned to the queue.');
    expect((await axe(container)).violations).toEqual([]);
  });

  it("puts the server's validation error on its field and keeps what was typed", async () => {
    answer = new ApiProblem(400, {
      code: 'validation',
      title: 'Validation failed',
      errors: { Reason: ['Say why the case is being reopened.'] },
    });
    const { u } = mount(caseDetail({}, { status: 'Closed', primaryInvestigatorUserId: 'inv' }), supervisor);
    await u.click(screen.getByRole('button', { name: 'Reopen' }));
    const reason = screen.getByRole('textbox', { name: /Reason/ });
    await u.type(reason, '   x');
    await u.click(screen.getByRole('button', { name: 'Reopen case' }));
    await waitFor(() => expect(reason).toHaveAccessibleDescription(/Say why the case is being reopened/));
    expect(reason).toHaveValue('   x');
  });

  it('counts what was typed as unsaved while it is sent, so a refusal of the send cannot restart the page over it', async () => {
    const { unsavedChanges } = await import('../../components/useUnsavedGuard');
    let release = () => {};
    hold = new Promise((resolve) => (release = resolve));
    answer = new ApiProblem(409, { code: 'agency-changed', title: 'Agency changed' });
    const { u } = mount(caseDetail({}, { status: 'Closed', primaryInvestigatorUserId: 'inv' }), supervisor);
    await u.click(screen.getByRole('button', { name: 'Reopen' }));
    const reason = screen.getByRole('textbox', { name: /Reason/ });
    await u.type(reason, 'New evidence');
    await waitFor(() => expect(unsavedChanges.any()).toBe(true));
    await u.click(screen.getByRole('button', { name: 'Reopen case' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(unsavedChanges.any()).toBe(true); // sending: still the tab's work (classic B0, D17)
    release();
    hold = undefined;
    await waitFor(() => expect(screen.getByRole('button', { name: 'Reopen case' })).toBeEnabled());
    expect(reason).toHaveValue('New evidence');
    expect(unsavedChanges.any()).toBe(true);
  });

  it('names the request it approves, as shown', async () => {
    const shown = active('inv', { approval: { pending: pending(), returned: null, selfApprovalAllowed: false } });
    const { u } = mount(shown, supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    await u.click(
      within(screen.getByRole('form', { name: 'Approve closure' })).getByRole('button', { name: 'Approve closure' }),
    );
    await waitFor(() =>
      expect(sent[0]).toEqual({ route: 'approve', caseId: 'c1', body: { requestId: 'r1', note: null } }),
    );
  });

  it('keeps the form and reads the case again when the request changed meanwhile', async () => {
    answer = new ApiProblem(409, {
      code: 'concurrency',
      title: 'Changed',
      detail: 'Another request is waiting on this case now. Read it before you decide.',
    });
    const shown = active('inv', { approval: { pending: pending(), returned: null, selfApprovalAllowed: false } });
    const { u, client } = mount(shown, supervisor);
    client.setQueryData(['cases', 'detail', 'c1'], shown);
    await u.click(screen.getByRole('button', { name: 'Return request' }));
    await u.type(screen.getByRole('textbox', { name: /What still has to be done/ }), 'Interview the neighbour.');
    await u.click(
      within(screen.getByRole('form', { name: 'Return request' })).getByRole('button', {
        name: 'Return to investigator',
      }),
    );
    expect(await screen.findByText(/Another request is waiting on this case now/)).toBeInTheDocument();
    expect(sent[0]).toMatchObject({
      route: 'returnRequest',
      body: { requestId: 'r1', note: 'Interview the neighbour.' },
    });
    expect(screen.getByRole('textbox', { name: /What still has to be done/ })).toHaveValue('Interview the neighbour.');
    expect(client.getQueryState(['cases', 'detail', 'c1'])?.isInvalidated).toBe(true);
  });

  it('prefills a request asked again after a return', async () => {
    const returned = pending({
      kind: 'Suspend',
      disposition: 'LeadsExhausted',
      reason: 'Nothing left to try.',
      outcome: 'Returned',
    });
    const { u } = mount(
      active('me', { approval: { pending: null, returned, selfApprovalAllowed: false } }),
      investigator,
    );
    await u.click(screen.getByRole('button', { name: 'Ask to suspend' }));
    expect(screen.getByRole('textbox', { name: /Explanation/ })).toHaveValue('Nothing left to try.');
    expect(screen.getByRole('button', { name: /Suspension reason/ })).toHaveTextContent('Leads exhausted');
  });

  it('warns about open tasks and filings before ending the case', async () => {
    const { u } = mount(
      caseDetail({}, { status: 'Active', primaryInvestigatorUserId: 'inv', openTaskCount: 2, filingDraftCount: 1 }),
      supervisor,
    );
    await u.click(screen.getByRole('button', { name: 'Suspend' }));
    expect(screen.getByText(/2 open tasks/)).toBeInTheDocument();
    expect(screen.getByText(/1 filing is a draft/)).toBeInTheDocument();
  });

  it('leaves out of the choices the reader who sees the case only through its unit, and starts a task for no one', async () => {
    // Naming themselves would write a grant that opens the incident to them, which the server refuses.
    const hidden = active('inv', { incidentHidden: true });
    const { u } = mount(hidden, supervisor);
    await u.click(screen.getByRole('button', { name: 'Reassign' }));
    await u.click(screen.getByRole('button', { name: /Investigator/ }));
    expect(await screen.findByRole('option', { name: /Dana Whitfield/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /Me Myself/ })).not.toBeInTheDocument();
    expect(stepSpec('assignTask', hidden, false)?.help).toMatch(/^Give a colleague a piece of work/);
    expect(stepSpec('assignTask', active('inv'), false)?.help).toMatch(/^Give yourself or a colleague/);
    const ctx = {
      zone: 'America/Chicago',
      modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' },
    } as const;
    const unassigned = (incidentHidden: boolean) =>
      caseDetail({ incidentHidden }, { status: 'Unassigned', primaryInvestigatorUserId: null });
    expect(initialValues('assignTask', unassigned(true), 'me', ctx).investigator).toBe('');
    expect(initialValues('assignTask', unassigned(false), 'me', ctx).investigator).toBe('me');
  });
});

describe('a step whose subject changes while its form is open', () => {
  const waitingOn = (r: CaseClosureRequest) =>
    active('inv', { approval: { pending: r, returned: null, selfApprovalAllowed: false } });

  it('closes an approval when another request is waiting now, and says so, sending nothing', async () => {
    const { u, show } = mount(waitingOn(pending()), supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    expect(screen.getByRole('form', { name: 'Approve closure' })).toBeInTheDocument();
    // The investigator withdrew it and asked again; a refetch brings the new one.
    show(waitingOn(pending({ id: 'r2', dispositionLabel: 'Handled by patrol' })));
    expect(await screen.findByText(/The request changed while the form was open/)).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Approve closure' })).toBeNull();
    expect(sent).toHaveLength(0);
  });

  it('closes the form when a send fails with anything but a 409 after the case changed during it', async () => {
    let release!: () => void;
    hold = new Promise<void>((r) => (release = r));
    answer = new ApiProblem(500, { code: 'server-error', title: 'Failed', detail: 'It broke.' });
    const { u, show } = mount(waitingOn(pending()), supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    await u.click(
      within(screen.getByRole('form', { name: 'Approve closure' })).getByRole('button', { name: /^Approve/ }),
    );
    await waitFor(() => expect(sent).toHaveLength(1));
    // Another request is waiting now, read while the send is out; the send then fails.
    show(waitingOn(pending({ id: 'r2', dispositionLabel: 'Handled by patrol' })));
    release();
    expect(await screen.findByText(/The request changed while the form was open/)).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Approve closure' })).toBeNull();
  });

  it('keeps the form and the server words when a send is refused as a 409 after the case changed during it', async () => {
    let release!: () => void;
    hold = new Promise<void>((r) => (release = r));
    answer = new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Another request is waiting now.' });
    const { u, show } = mount(waitingOn(pending()), supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    await u.click(
      within(screen.getByRole('form', { name: 'Approve closure' })).getByRole('button', { name: /^Approve/ }),
    );
    await waitFor(() => expect(sent).toHaveLength(1));
    // Another request is waiting now, read while the send is out; the send then fails.
    show(waitingOn(pending({ id: 'r2', dispositionLabel: 'Handled by patrol' })));
    release();
    expect(await screen.findByText(/Another request is waiting now/)).toBeInTheDocument();
    expect(screen.getByRole('form', { name: 'Approve closure' })).toBeInTheDocument();
    expect(screen.queryByText(/The request changed while the form was open/)).toBeNull();
  });

  it('closes the form when the re-read after a 409 shows another request', async () => {
    answer = new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Another request is waiting now.' });
    const { u, show } = mount(waitingOn(pending()), supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    await u.click(
      within(screen.getByRole('form', { name: 'Approve closure' })).getByRole('button', { name: /^Approve/ }),
    );
    expect(await screen.findByText(/Another request is waiting now/)).toBeInTheDocument();
    show(waitingOn(pending({ id: 'r2', dispositionLabel: 'Handled by patrol' })));
    expect(await screen.findByText(/The request changed while the form was open/)).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Approve closure' })).toBeNull();
  });

  it('closes the form on a later change even after an earlier 409 that left it as it was', async () => {
    answer = new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Another request is waiting now.' });
    const { u, show } = mount(waitingOn(pending()), supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    const approve = () =>
      within(screen.getByRole('form', { name: 'Approve closure' })).getByRole('button', { name: /^Approve/ });
    await u.click(approve());
    expect(await screen.findByText(/Another request is waiting now/)).toBeInTheDocument();
    // The next send clears the 409's hold; it fails differently, and the case changed meanwhile.
    let release!: () => void;
    hold = new Promise<void>((r) => (release = r));
    answer = new ApiProblem(500, { code: 'server-error', title: 'Failed', detail: 'It broke.' });
    await u.click(approve());
    await waitFor(() => expect(sent).toHaveLength(2));
    show(waitingOn(pending({ id: 'r2', dispositionLabel: 'Handled by patrol' })));
    release();
    expect(await screen.findByText(/The request changed while the form was open/)).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Approve closure' })).toBeNull();
  });

  it('closes the form when the step is lost again after a 409 while it was lost, and came back', async () => {
    const held = (status: 'Active' | 'Suspended') => caseDetail({}, { status, primaryInvestigatorUserId: 'inv' });
    let release!: () => void;
    hold = new Promise<void>((r) => (release = r));
    answer = new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'The case changed.' });
    const { u, show } = mount(held('Active'), supervisor);
    await u.click(screen.getByRole('button', { name: 'Return to queue' }));
    await u.type(screen.getByRole('textbox', { name: /Reason/ }), 'Wrong unit.');
    await u.click(
      within(screen.getByRole('form', { name: 'Return to queue' })).getByRole('button', { name: /^Return/ }),
    );
    await waitFor(() => expect(sent).toHaveLength(1));
    show(held('Suspended'));
    release();
    expect(await screen.findByText(/The case changed\./)).toBeInTheDocument();
    show(held('Active'));
    show(held('Suspended'));
    expect(await screen.findByText(/that step is no longer offered/)).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Return to queue' })).toBeNull();
  });

  it('asks before a form with typed text is dropped for another step', async () => {
    const { u } = mount(active('inv'), supervisor);
    await u.click(screen.getByRole('button', { name: 'Return to queue' }));
    await u.type(screen.getByRole('textbox', { name: /Reason/ }), 'Wrong unit.');
    await u.click(screen.getByRole('button', { name: 'Change status' }));
    const dialog = screen.getByRole('alertdialog', { name: 'Discard what you typed?' });
    await u.click(within(dialog).getByRole('button', { name: 'Keep typing' }));
    expect(screen.getByRole('textbox', { name: /Reason/ })).toHaveValue('Wrong unit.');
  });
});

describe('withdrawing a request', () => {
  it('asks first, with the safe choice focused, then withdraws', async () => {
    const { u } = mount(
      active('me', {
        approval: { pending: pending({ requestedByUserId: 'me' }), returned: null, selfApprovalAllowed: false },
      }),
      investigator,
    );
    await u.click(screen.getByRole('button', { name: 'Withdraw request' }));
    const dialog = screen.getByRole('alertdialog', { name: 'Withdraw the request?' });
    expect(within(dialog).getByRole('button', { name: 'Keep it' })).toHaveFocus();
    expect(sent).toHaveLength(0);
    await u.click(within(dialog).getByRole('button', { name: 'Withdraw request' }));
    await waitFor(() => expect(sent[0]).toEqual({ route: 'withdraw', caseId: 'c1', body: undefined }));
    expect(await screen.findByText('Request withdrawn.')).toBeInTheDocument();
  });
});

describe('the dispositions a Close offers', () => {
  it('never offers closing at intake, and clearing exceptionally only where it is offered', () => {
    const codes = closeChoices(true).map((c) => c.code);
    expect(codes).not.toContain('ClosedAtIntake');
    expect(codes).not.toContain('ClearedExceptionally');
    expect(codes).toContain('ClearedByArrest');
    const clearing = closeChoices(false, true).map((c) => c.code);
    expect(clearing).toContain('ClearedExceptionally');
    expect(clearing).not.toContain('ClosedAtIntake');
  });

  it('offers "Cleared by arrest" only when the reader knows an arrest is linked, not when that is withheld', () => {
    expect(closeChoices(false).map((c) => c.code)).not.toContain('ClearedByArrest');
    expect(closeChoices(null).map((c) => c.code)).not.toContain('ClearedByArrest');
  });
});

describe('closing as cleared by exceptional means', () => {
  const clearer = who('case.read', 'case.work', 'case.supervise', 'incident.clear');
  const open: IncidentState = { status: 'Open', isVoided: false, isDeleted: false };
  const form = () => screen.getByRole('form', { name: /close/i });

  async function chooseClearance(u: ReturnType<typeof userEvent.setup>) {
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    await u.click(screen.getByRole('option', { name: 'Cleared by exceptional means' }));
    await u.click(await screen.findByRole('button', { name: /Reason \(DE 4\)/ }));
    await u.click(await screen.findByRole('option', { name: /Victim Refused/ }));
  }

  it('closes in one step for a holder of incident.clear, with the reason, the date and the four conditions', async () => {
    const { u, container } = mount(active('inv'), clearer, open);
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    expect(
      screen.getByText(/Only "Cleared by exceptional means" also clears the incident in NIBRS/),
    ).toBeInTheDocument();
    await chooseClearance(u);
    for (const condition of lists.rules.exceptionalClearanceConditions)
      expect(screen.getByText(condition)).toBeInTheDocument();
    // The agency's today, as the classic form started it.
    expect(screen.getByLabelText(/Cleared on \(DE 5\)/)).toHaveValue('2026-11-27');
    await u.click(screen.getByText('All four conditions are met'));
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'The victim declined to prosecute.');
    expect((await axe(container)).violations).toEqual([]);
    await u.click(within(form()).getByRole('button', { name: 'Close case' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({
      route: 'close',
      caseId: 'c1',
      body: {
        disposition: 'ClearedExceptionally',
        reason: 'The victim declined to prosecute.',
        exceptionalClearance: { code: 'D', date: '2026-11-27', conditionsConfirmed: true },
      },
    });
    expect(await screen.findByText('Case closed.')).toBeInTheDocument();
  });

  it('reads the incident anew once a closure clears it, its NIBRS view and its read by number', async () => {
    const { u, client } = mount(active('inv'), clearer, open);
    const invalidated = vi.spyOn(client, 'invalidateQueries');
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await chooseClearance(u);
    await u.click(screen.getByText('All four conditions are met'));
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'Declined.');
    await u.click(within(form()).getByRole('button', { name: 'Close case' }));
    expect(await screen.findByText('Case closed.')).toBeInTheDocument();
    const keys = invalidated.mock.calls.map(([filters]) => JSON.stringify(filters?.queryKey));
    expect(keys).toContain(JSON.stringify(['incidents', 'detail', 'i1']));
    expect(keys).toContain(JSON.stringify(['incidents', 'by-number', 41]));
  });

  it('leaves the incident alone when a closure does not clear it', async () => {
    const { u, client } = mount(active('inv'), clearer, open);
    const invalidated = vi.spyOn(client, 'invalidateQueries');
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    await u.click(screen.getByRole('option', { name: 'Unfounded' }));
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'No offense.');
    await u.click(within(form()).getByRole('button', { name: 'Close case' }));
    expect(await screen.findByText('Case closed.')).toBeInTheDocument();
    const keys = invalidated.mock.calls.map(([filters]) => JSON.stringify(filters?.queryKey));
    expect(keys).not.toContain(JSON.stringify(['incidents', 'detail', 'i1']));
  });

  it('sends it for approval from a primary investigator who may not clear the incident, though the agency lets them close', async () => {
    const { u } = mount(
      active('me', { approval: { pending: null, returned: null, selfApprovalAllowed: true } }),
      investigator,
      open,
    );
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    expect(within(form()).getByRole('button', { name: 'Close case' })).toBeInTheDocument();
    await chooseClearance(u);
    // The choice turns the one-step close into a request: a holder of the clearance permission approves it.
    expect(within(form()).getByRole('button', { name: 'Send for approval' })).toBeInTheDocument();
    expect(screen.getByText(/a supervisor who holds the clearance permission approves it/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/Cleared on \(DE 5\)/), { target: { value: '2026-11-26' } });
    await u.click(screen.getByText('All four conditions are met'));
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'Victim declined.');
    await u.click(within(form()).getByRole('button', { name: 'Send for approval' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toEqual({
      route: 'requestClosure',
      caseId: 'c1',
      body: {
        disposition: 'ClearedExceptionally',
        reason: 'Victim declined.',
        exceptionalClearance: { code: 'D', date: '2026-11-26', conditionsConfirmed: true },
      },
    });
    expect(await screen.findByText(/Closure sent for approval/)).toBeInTheDocument();
  });

  it('checks the reason, a date not after today and the conditions before sending', async () => {
    const { u } = mount(active('inv'), clearer, open);
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    await u.click(screen.getByRole('option', { name: 'Cleared by exceptional means' }));
    fireEvent.change(await screen.findByLabelText(/Cleared on \(DE 5\)/), { target: { value: '2026-11-28' } });
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'Declined.');
    await u.click(within(form()).getByRole('button', { name: 'Close case' }));
    const summary = await screen.findByRole('alert', { name: /3 fields need attention/ });
    expect(sent).toHaveLength(0);
    expect(
      within(summary).getByRole('link', { name: /Reason \(DE 4\): Choose how the incident was cleared/ }),
    ).toHaveAttribute('href', '#case-step-close-clearance');
    expect(within(summary).getByRole('link', { name: /Cleared on \(DE 5\): .*can't be after today/ })).toHaveAttribute(
      'href',
      '#case-step-close-clearedOn',
    );
    expect(
      within(summary).getByRole('link', { name: /The four conditions: Confirm all four conditions/ }),
    ).toHaveAttribute('href', '#case-step-close-conditionsMet');
  });

  it("puts the server's refusal of the clearance on its fields, by the names the validators give them", async () => {
    // As the API answers them (CaseApiTests, the exceptional clearance the validators refuse).
    answer = new ApiProblem(400, {
      code: 'validation',
      title: 'Validation failed',
      errors: {
        Code: ['Choose how the incident was cleared exceptionally: A to E.'],
        Date: ['Enter the date the incident was cleared.'],
        ConditionsConfirmed: ['Confirm all four conditions for an exceptional clearance.'],
      },
    });
    const { u } = mount(active('inv'), clearer, open);
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await chooseClearance(u);
    await u.click(screen.getByText('All four conditions are met'));
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'Declined.');
    await u.click(within(form()).getByRole('button', { name: 'Close case' }));
    // Every one on its field: none is left unplaced in the summary.
    const summary = await screen.findByRole('alert', { name: /3 fields need attention/ });
    expect(within(summary).getAllByRole('listitem')).toHaveLength(3);
    expect(within(summary).getByRole('link', { name: /^Reason \(DE 4\)/ })).toHaveAttribute(
      'href',
      '#case-step-close-clearance',
    );
    expect(within(summary).getByRole('link', { name: /^Cleared on \(DE 5\)/ })).toHaveAttribute(
      'href',
      '#case-step-close-clearedOn',
    );
    expect(within(summary).getByRole('link', { name: /^The four conditions/ })).toHaveAttribute(
      'href',
      '#case-step-close-conditionsMet',
    );
    // Kept as typed.
    expect(screen.getByRole('textbox', { name: /Explanation/ })).toHaveValue('Declined.');
  });

  it('is not offered on an archived or unread incident, nor to a supervisor who may not clear it and does not work the case', async () => {
    for (const [user, incident] of [
      [clearer, { ...open, status: 'Archived' }],
      [clearer, undefined],
      [supervisor, open],
    ] as const) {
      const { u, unmount } = mount(active('inv'), user, incident);
      await u.click(screen.getByRole('button', { name: 'Close case' }));
      await u.click(screen.getByRole('button', { name: /Disposition/ }));
      expect(screen.getByRole('option', { name: 'Unfounded' })).toBeInTheDocument();
      expect(screen.queryByRole('option', { name: 'Cleared by exceptional means' })).toBeNull();
      expect(screen.queryByText(/also clears the incident in NIBRS/)).toBeNull();
      unmount();
    }
  });

  it('waits for the incident before the Close step opens, so a returned clearance is not lost to a late read', async () => {
    const client = new QueryClient();
    const ctx = {
      zone: 'America/Chicago',
      modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' },
    } as const;
    const detail = active('me');
    const view = render(
      <QueryClientProvider client={client}>
        <CaseSteps detail={detail} user={investigator} ctx={ctx} incidentPending />
      </QueryClientProvider>,
    );
    expect(screen.getByRole('button', { name: 'Ask to close' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Log activity' })).toBeEnabled();
    view.rerender(
      <QueryClientProvider client={client}>
        <CaseSteps detail={detail} user={investigator} ctx={ctx} incident={open} />
      </QueryClientProvider>,
    );
    expect(screen.getByRole('button', { name: 'Ask to close' })).toBeEnabled();
  });

  it('asks again with the clearance a returned request carried, its conditions to confirm again', async () => {
    const returned = pending({
      disposition: 'ClearedExceptionally',
      dispositionLabel: 'Cleared by exceptional means',
      exceptionalClearanceCode: 'D',
      exceptionalClearanceDate: '2026-11-25',
      reason: 'Victim declined.',
      requestedByUserId: 'me',
      outcome: 'Returned',
    });
    const { u } = mount(
      active('me', { approval: { pending: null, returned, selfApprovalAllowed: false } }),
      investigator,
      open,
    );
    await u.click(screen.getByRole('button', { name: 'Ask to close' }));
    expect(screen.getByRole('button', { name: /Disposition/ })).toHaveTextContent('Cleared by exceptional means');
    expect(await screen.findByRole('button', { name: /Reason \(DE 4\)/ })).toHaveTextContent(/Victim Refused/);
    expect(screen.getByLabelText(/Cleared on \(DE 5\)/)).toHaveValue('2026-11-25');
    expect(screen.getByRole('checkbox', { name: 'All four conditions are met' })).not.toBeChecked();
    expect(screen.getByRole('textbox', { name: /Explanation/ })).toHaveValue('Victim declined.');
  });

  it('draws the clearance fields while the reasons load, so the summary points at a field that is there', async () => {
    codeListsHeld = true;
    const { u } = mount(active('inv'), clearer, open);
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    await u.click(screen.getByRole('option', { name: 'Cleared by exceptional means' }));
    expect(screen.getByText('Loading the four conditions…')).toBeInTheDocument();
    await u.type(screen.getByRole('textbox', { name: /Explanation/ }), 'Declined.');
    await u.click(within(form()).getByRole('button', { name: 'Close case' }));
    const summary = await screen.findByRole('alert', { name: /fields need attention/ });
    expect(sent).toHaveLength(0);
    for (const id of ['case-step-close-clearance', 'case-step-close-conditionsMet']) {
      expect(
        within(summary).getByRole('link', {
          name: new RegExp(id === 'case-step-close-clearance' ? '^Reason' : '^The four'),
        }),
      ).toHaveAttribute('href', `#${id}`);
      expect(document.getElementById(id)).not.toBeNull();
    }
  });

  it("tells how a prosecutor's decline other than for probable cause is reported", async () => {
    const { u } = mount(active('inv'), clearer, open);
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    await u.click(screen.getByRole('option', { name: 'Prosecution declined' }));
    expect(
      screen.getByText(/is reported by closing as “Cleared by exceptional means” with reason B/),
    ).toBeInTheDocument();
    expect(screen.queryByLabelText(/Cleared on \(DE 5\)/)).toBeNull();
  });
});
