// The case's steps with the API replaced: which form opens and with what, the request each sends (asking or doing,
// by the user's role and the agency's setting), errors on their fields, the re-read before an approval, and the
// choices a Close offers.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { CaseClosureRequest, CaseDetail } from './api';
import { closeChoices } from './caseCodes';
import { caseDetail } from './fixtures';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
}));

const sent: { route: string; caseId: string; body?: unknown }[] = [];
let answer: CaseDetail | undefined | Error;
let reread: CaseDetail;
const route = (name: string) => (caseId: string, body?: unknown) => {
  sent.push({ route: name, caseId, body });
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
  caseQuery: (id: string) => ({ queryKey: ['cases', 'detail', id], queryFn: () => Promise.resolve(reread) }),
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

const { CaseSteps } = await import('./CaseSteps');

const who = (...permissions: string[]) => ({ userId: 'me', permissions }) as unknown as CurrentUser;
const supervisor = who('case.read', 'case.work', 'case.supervise');
const investigator = who('case.read', 'case.work');

function mount(detail: CaseDetail, user: CurrentUser) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <CaseSteps detail={detail} user={user} />
    </QueryClientProvider>,
  );
  return { ...view, client, u: userEvent.setup() };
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

  it('sends nothing when the request waiting is no longer the one on screen', async () => {
    const shown = active('inv', { approval: { pending: pending(), returned: null, selfApprovalAllowed: false } });
    reread = active('inv', {
      approval: {
        pending: pending({ id: 'r2', dispositionLabel: 'Handled by patrol' }),
        returned: null,
        selfApprovalAllowed: false,
      },
    });
    const { u } = mount(shown, supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    await u.click(
      within(screen.getByRole('form', { name: 'Approve closure' })).getByRole('button', { name: 'Approve closure' }),
    );
    expect(await screen.findByText(/The request changed while you were reading it/)).toBeInTheDocument();
    expect(sent).toHaveLength(0);
  });

  it('approves the request on screen once the re-read finds it still waiting', async () => {
    const shown = active('inv', { approval: { pending: pending(), returned: null, selfApprovalAllowed: false } });
    reread = shown;
    const { u } = mount(shown, supervisor);
    await u.click(screen.getByRole('button', { name: 'Approve closure' }));
    await u.click(
      within(screen.getByRole('form', { name: 'Approve closure' })).getByRole('button', { name: 'Approve closure' }),
    );
    await waitFor(() => expect(sent[0]).toEqual({ route: 'approve', caseId: 'c1', body: { note: null } }));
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
});

describe('the dispositions a Close offers', () => {
  it('never offers closing at intake or clearing exceptionally', () => {
    const codes = closeChoices(true).map((c) => c.code);
    expect(codes).not.toContain('ClosedAtIntake');
    expect(codes).not.toContain('ClearedExceptionally');
    expect(codes).toContain('ClearedByArrest');
  });

  it('offers "Cleared by arrest" only when the reader knows an arrest is linked, not when that is withheld', () => {
    expect(closeChoices(false).map((c) => c.code)).not.toContain('ClearedByArrest');
    expect(closeChoices(null).map((c) => c.code)).not.toContain('ClearedByArrest');
  });
});
