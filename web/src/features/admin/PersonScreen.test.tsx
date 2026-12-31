// The person screen mounted with the API replaced: a person's unit assignments newest first with where each stands on the
// agency's today, what adding, ending and cancelling send (agency-local dates), what each state offers, one's own screen
// read-only, and refusals shown as the server words them (a second primary assignment, nobody changing their own).
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { unsavedChanges } from '../../components/useUnsavedGuard';
import type { CurrentUser } from '../../auth/session';
import type { OrgUnit, Personnel, Shift, UnitAssignment } from './api';

const P2 = '22222222-2222-4222-8222-222222222222';
const ME = '99999999-9999-4999-8999-999999999999';

const mock = vi.hoisted(() => ({
  personnel: vi.fn<() => Promise<Personnel[]>>(),
  assignments: vi.fn<(userId: string) => Promise<UnitAssignment[]>>(),
  units: vi.fn<() => Promise<OrgUnit[]>>(),
  shifts: vi.fn<() => Promise<Shift[]>>(),
  assign: vi.fn(),
  end: vi.fn(),
  cancel: vi.fn(),
  badge: vi.fn(),
  permissions: [] as string[],
  me: '',
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: mock.me, permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, search }: { children: ReactNode; to: string; search?: { inactive?: boolean } }) => (
    <a href={`/app${to}${search?.inactive ? '?inactive=true' : ''}`}>{children}</a>
  ),
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago' }, error: null }),
}));
// The agency's today, fixed: what can be ended or cancelled depends on it.
vi.mock('./dates', async (original) => ({
  ...(await original<typeof import('./dates')>()),
  todayIn: () => '2026-12-09',
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  personQuery: (userId: string) => ({
    queryKey: ['admin', 'personnel', userId, 'person'],
    queryFn: async () => {
      const found = (await mock.personnel()).find((p) => p.userId === userId);
      if (!found) throw new ApiProblem(404, { status: 404, code: 'not-found', detail: 'User not found.' });
      return found;
    },
  }),
  userAssignmentsQuery: (userId: string) => ({
    queryKey: ['admin', 'personnel', userId, 'assignments'],
    queryFn: () => mock.assignments(userId),
  }),
  unitsQuery: { queryKey: ['admin', 'units'], queryFn: () => mock.units() },
  shiftsQuery: { queryKey: ['admin', 'shifts'], queryFn: () => mock.shifts() },
  assignUser: (...args: unknown[]) => mock.assign(...args) as unknown,
  endAssignment: (...args: unknown[]) => mock.end(...args) as unknown,
  cancelAssignment: (...args: unknown[]) => mock.cancel(...args) as unknown,
  setBadgeNumber: (...args: unknown[]) => mock.badge(...args) as unknown,
}));

const { PersonScreen } = await import('./PersonScreen');

const person = (userId: string, displayName: string, over: Partial<Personnel> = {}): Personnel => ({
  userId,
  displayName,
  email: null,
  isActive: true,
  roles: [],
  primaryUnitId: 'patrol',
  primaryUnitName: 'Patrol',
  unitEndsOn: null,
  roleEndsOn: null,
  ...over,
});

const assignment = (id: string, unitName: string, over: Partial<UnitAssignment> = {}): UnitAssignment => ({
  id,
  userId: P2,
  unitId: unitName.toLowerCase(),
  unitName,
  position: 0,
  kind: 0,
  shiftId: null,
  shiftName: null,
  startsOn: '2026-11-01',
  endsOn: null,
  isCancelled: false,
  isCurrent: true,
  version: 4,
  ...over,
});

const unit = (id: string, name: string, parentId: string | null, over: Partial<OrgUnit> = {}): OrgUnit => ({
  id,
  parentId,
  name,
  code: null,
  kind: 0,
  typeLabel: null,
  isActive: true,
  depth: parentId ? 1 : 0,
  version: 1,
  defaultRestriction: null,
  ...over,
});

const history = [
  assignment('ended', 'Traffic', { startsOn: '2026-01-01', endsOn: '2026-10-31', isCurrent: false }),
  assignment('current', 'Patrol', { shiftId: 's1', shiftName: 'Days' }),
  assignment('future', 'Burglary', {
    kind: 1,
    position: 1,
    startsOn: '2026-12-20',
    endsOn: '2026-12-31',
    isCurrent: false,
  }),
  assignment('cancelled', 'Robbery', { kind: 1, startsOn: '2026-12-09', isCancelled: true, isCurrent: false }),
];

let client: QueryClient;

function show(userId = P2) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <PersonScreen userId={userId} />
    </QueryClientProvider>,
  );
}

const card = (unitName: string) =>
  within(screen.getByRole('list', { name: /^Unit assignments of/ }))
    .getAllByRole('listitem')
    .find((li) => within(li).queryByRole('heading', { name: unitName })) as HTMLElement;

beforeEach(() => {
  mock.me = ME;
  mock.permissions = ['admin.org', 'config.read'];
  mock.personnel.mockReset().mockResolvedValue([person(P2, 'Zoe Hart'), person(ME, 'Ada Admin')]);
  mock.assignments.mockReset().mockResolvedValue(history);
  mock.units
    .mockReset()
    .mockResolvedValue([
      unit('inv', 'Investigations', null, { kind: 1 }),
      unit('burglary', 'Burglary', 'inv'),
      unit('old', 'Old unit', null, { isActive: false }),
      unit('patrol', 'Patrol', null),
    ]);
  mock.shifts.mockReset().mockResolvedValue([
    {
      id: 's1',
      name: 'Days',
      startsAt: '07:00:00',
      endsAt: '15:00:00',
      crossesMidnight: false,
      isActive: true,
      version: 1,
    },
    {
      id: 's2',
      name: 'Retired',
      startsAt: '08:00:00',
      endsAt: '16:00:00',
      crossesMidnight: false,
      isActive: false,
      version: 1,
    },
  ]);
  mock.assign.mockReset().mockResolvedValue({ id: 'new' });
  mock.end.mockReset().mockResolvedValue(undefined);
  mock.cancel.mockReset().mockResolvedValue(undefined);
  mock.badge.mockReset().mockResolvedValue(undefined);
});

describe('the person screen', () => {
  it('shows the person and their assignments newest first, each with where it stands, and passes axe', async () => {
    const { container } = show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Zoe Hart' })).toBeInTheDocument();
    expect(screen.getByText('Active account · Primary unit today: Patrol')).toBeInTheDocument();
    const list = await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    expect(
      within(list)
        .getAllByRole('heading')
        .map((h) => h.textContent),
    ).toEqual(['Burglary', 'Robbery', 'Patrol', 'Traffic']);
    expect(card('Burglary')).toHaveTextContent('Starts later · Dec 20, 2026 to Dec 31, 2026');
    expect(card('Burglary')).toHaveTextContent('Supervisor · Temporary · No shift');
    expect(card('Robbery')).toHaveTextContent('Cancelled · From Dec 9, 2026');
    expect(card('Patrol')).toHaveTextContent('Current · From Nov 1, 2026');
    expect(card('Patrol')).toHaveTextContent('Member · Primary · Days shift');
    expect(card('Traffic')).toHaveTextContent('Ended · Jan 1, 2026 to Oct 31, 2026');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers ending until an assignment is over, and cancelling only before it has started', async () => {
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    // Started: end it, never cancel it.
    expect(
      within(card('Patrol')).getByRole('button', { name: 'End of the assignment to Patrol from Nov 1, 2026' }),
    ).toBeInTheDocument();
    expect(within(card('Patrol')).queryByRole('button', { name: /^Cancel/ })).toBeNull();
    // Not started: either, its end already set.
    expect(within(card('Burglary')).getByRole('button', { name: /^Change the end/ })).toBeInTheDocument();
    expect(
      within(card('Burglary')).getByRole('button', { name: 'Cancel the assignment to Burglary from Dec 20, 2026' }),
    ).toBeInTheDocument();
    // History is not changed: nothing on an ended or a cancelled one.
    expect(within(card('Traffic')).queryByRole('button')).toBeNull();
    expect(within(card('Robbery')).queryByRole('button')).toBeNull();
  });

  it('adds an assignment to an active unit and shift, sent with agency-local dates', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Add an assignment' }));
    const dialog = await screen.findByRole('dialog', { name: 'Assign Zoe Hart to a unit' });
    await u.click(await within(dialog).findByRole('button', { name: /Unit/ }));
    // Only active units are offered, by their place in the tree.
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Investigations',
      'Investigations › Burglary',
      'Patrol',
    ]);
    await u.click(screen.getByRole('option', { name: 'Investigations › Burglary' }));
    await u.click(within(dialog).getByRole('button', { name: /Kind/ }));
    await u.click(await screen.findByRole('option', { name: 'Temporary' }));
    await u.click(within(dialog).getByRole('button', { name: /Shift/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'No shift',
      'Days (07:00 to 15:00)',
    ]);
    await u.click(screen.getByRole('option', { name: 'Days (07:00 to 15:00)' }));
    const starts = within(dialog).getByLabelText(/^Starts on/);
    expect(starts).toHaveValue('2026-12-09');
    await u.type(within(dialog).getByLabelText(/^Ends on/), '2026-12-31');
    await u.click(within(dialog).getByRole('button', { name: 'Assign' }));
    await waitFor(() =>
      expect(mock.assign).toHaveBeenCalledWith(P2, {
        unitId: 'burglary',
        position: 0,
        kind: 1,
        shiftId: 's1',
        startsOn: '2026-12-09',
        endsOn: '2026-12-31',
        confirmRestrictedAccess: false,
      }),
    );
    expect(
      await screen.findByText('Zoe Hart is assigned to Investigations › Burglary from Dec 9, 2026.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('reads the person, the personnel list and the units’ members again after each change', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    const reread = () => {
      // The person's assignments sit under the personnel key, the members of a unit under the units key.
      expect(invalidate).toHaveBeenCalledWith({ queryKey: ['admin', 'personnel'] });
      expect(invalidate).toHaveBeenCalledWith({ queryKey: ['admin', 'units'] });
      // What they may do follows their units, where the agency organizes access by unit.
      expect(invalidate).toHaveBeenCalledWith({ queryKey: ['admin', 'person-access', P2] });
      invalidate.mockClear();
    };

    await u.click(screen.getByRole('button', { name: 'Add an assignment' }));
    let dialog = await screen.findByRole('dialog', { name: 'Assign Zoe Hart to a unit' });
    await u.click(await within(dialog).findByRole('button', { name: /Unit/ }));
    await u.click(await screen.findByRole('option', { name: 'Patrol' }));
    await u.click(within(dialog).getByRole('button', { name: 'Assign' }));
    await screen.findByText(/^Zoe Hart is assigned to Patrol/);
    reread();

    await u.click(within(card('Patrol')).getByRole('button', { name: /^End/ }));
    dialog = await screen.findByRole('dialog', { name: 'End the assignment to Patrol' });
    await u.click(within(dialog).getByRole('button', { name: 'End the assignment' }));
    await screen.findByText(/^The assignment to Patrol ends on/);
    reread();

    await u.click(within(card('Burglary')).getByRole('button', { name: /^Cancel the assignment/ }));
    const ask = await screen.findByRole('alertdialog', { name: 'Cancel the assignment to Burglary?' });
    await u.click(within(ask).getByRole('button', { name: 'Cancel the assignment' }));
    await screen.findByText(/^The assignment to Burglary from Dec 20, 2026 is cancelled\./);
    reread();
  });

  it('checks the unit and the dates before sending anything', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Add an assignment' }));
    const dialog = await screen.findByRole('dialog', { name: 'Assign Zoe Hart to a unit' });
    await within(dialog).findByRole('button', { name: /Unit/ });
    await u.type(within(dialog).getByLabelText(/^Ends on/), '2026-12-01');
    await u.click(within(dialog).getByRole('button', { name: 'Assign' }));
    expect(await within(dialog).findByText('Choose a unit.')).toBeInTheDocument();
    expect(within(dialog).getByText('An assignment ends on or after the day it starts.')).toBeInTheDocument();
    expect(mock.assign).not.toHaveBeenCalled();
  });

  it('shows a refusal of a second primary assignment as the server words it, in the dialog, and reads the history again', async () => {
    mock.assign.mockRejectedValue(
      new ApiProblem(422, {
        title: 'Refused',
        status: 422,
        code: 'refused',
        detail:
          'Someone has one primary assignment at a time; the one that starts 2026-11-01 covers these dates. End it first.',
      }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Add an assignment' }));
    const dialog = await screen.findByRole('dialog', { name: 'Assign Zoe Hart to a unit' });
    await u.click(await within(dialog).findByRole('button', { name: /Unit/ }));
    await u.click(await screen.findByRole('option', { name: 'Patrol' }));
    const before = mock.assignments.mock.calls.length;
    await u.click(within(dialog).getByRole('button', { name: 'Assign' }));
    expect(
      await within(dialog).findByText(
        'Someone has one primary assignment at a time; the one that starts 2026-11-01 covers these dates. End it first.',
      ),
    ).toBeInTheDocument();
    await waitFor(() => expect(mock.assignments.mock.calls.length).toBeGreaterThan(before));
  });

  it('puts the server’s refusal of a date on its field', async () => {
    mock.assign.mockRejectedValue(
      new ApiProblem(400, {
        title: 'Validation',
        status: 400,
        code: 'validation',
        errors: { StartsOn: ['Give the day the assignment starts.'] },
      }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Add an assignment' }));
    const dialog = await screen.findByRole('dialog', { name: 'Assign Zoe Hart to a unit' });
    await u.click(await within(dialog).findByRole('button', { name: /Unit/ }));
    await u.click(await screen.findByRole('option', { name: 'Patrol' }));
    await u.click(within(dialog).getByRole('button', { name: 'Assign' }));
    const starts = within(dialog).getByLabelText(/^Starts on/);
    await waitFor(() => expect(starts).toHaveAccessibleDescription(/Give the day the assignment starts\./));
  });

  const opensCases = new ApiProblem(422, {
    title: 'Confirm restricted access',
    status: 422,
    code: 'confirmation-required',
    permissions: ['case.read'],
    opens: [{ permission: 'case.read', area: 'Cases', description: 'See cases' }],
  });

  it('asks before an assignment that opens a limited module: kept open when it is not given, sent again when it is', async () => {
    mock.assign.mockRejectedValueOnce(opensCases).mockRejectedValueOnce(opensCases);
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Add an assignment' }));
    const dialog = await screen.findByRole('dialog', { name: 'Assign Zoe Hart to a unit' });
    await u.click(await within(dialog).findByRole('button', { name: /Unit/ }));
    await u.click(await screen.findByRole('option', { name: 'Patrol' }));
    await u.click(within(dialog).getByRole('button', { name: 'Assign' }));
    let ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    expect(ask).toHaveTextContent('Cases: See cases');
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(mock.assign).toHaveBeenCalledTimes(1);
    await u.click(within(dialog).getByRole('button', { name: 'Assign' }));
    ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    await u.click(within(ask).getByRole('button', { name: 'Give the access' }));
    await waitFor(() =>
      expect(mock.assign).toHaveBeenLastCalledWith(
        P2,
        expect.objectContaining({ unitId: 'patrol', confirmRestrictedAccess: true }),
      ),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('asks before a later last day that opens a limited module', async () => {
    mock.end.mockRejectedValueOnce(opensCases);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    await u.click(within(card('Patrol')).getByRole('button', { name: /^End/ }));
    const dialog = await screen.findByRole('dialog', { name: 'End the assignment to Patrol' });
    await u.click(within(dialog).getByRole('button', { name: 'End the assignment' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    await u.click(within(ask).getByRole('button', { name: 'Give the access' }));
    await waitFor(() =>
      expect(mock.end).toHaveBeenLastCalledWith('current', {
        endsOn: '2026-12-09',
        expectedVersion: 4,
        confirmRestrictedAccess: true,
      }),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('ends an assignment on the day chosen, its last day, sent as an agency-local date', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    await u.click(within(card('Patrol')).getByRole('button', { name: /^End/ }));
    const dialog = await screen.findByRole('dialog', { name: 'End the assignment to Patrol' });
    const last = within(dialog).getByLabelText(/^Last day/);
    // Today by default; a past day ends it at once.
    expect(last).toHaveValue('2026-12-09');
    expect((await axe(dialog)).violations).toEqual([]);
    await u.clear(last);
    await u.type(last, '2026-12-05');
    await u.click(within(dialog).getByRole('button', { name: 'End the assignment' }));
    await waitFor(() =>
      expect(mock.end).toHaveBeenCalledWith('current', {
        endsOn: '2026-12-05',
        expectedVersion: 4,
        confirmRestrictedAccess: false,
      }),
    );
    expect(await screen.findByText('The assignment to Patrol ends on Dec 5, 2026, its last day.')).toBeInTheDocument();
  });

  it('refuses an end of what somebody else has changed since, then shows it as it is now and sends that', async () => {
    mock.end.mockRejectedValueOnce(
      new ApiProblem(409, {
        title: 'Changed by someone else',
        status: 409,
        code: 'concurrency',
        detail:
          "Someone else changed this person's assignments since you read them. Read them again, then make your change.",
      }),
    );
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    await u.click(within(card('Patrol')).getByRole('button', { name: /^End/ }));
    const dialog = await screen.findByRole('dialog', { name: 'End the assignment to Patrol' });
    mock.assignments.mockResolvedValue(history.map((a) => ({ ...a, endsOn: a.endsOn ?? '2026-12-24', version: 5 })));
    await u.click(within(dialog).getByRole('button', { name: 'End the assignment' }));
    expect(await within(dialog).findByText(/^Someone else changed this person's assignments/)).toBeInTheDocument();
    expect(await within(dialog).findByText(/^Nov 1, 2026 to Dec 24, 2026\./)).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'End the assignment' }));
    await waitFor(() =>
      expect(mock.end).toHaveBeenLastCalledWith('current', {
        endsOn: '2026-12-09',
        expectedVersion: 5,
        confirmRestrictedAccess: false,
      }),
    );
  });

  it('does not send an end before the start', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    await u.click(within(card('Patrol')).getByRole('button', { name: /^End/ }));
    const dialog = await screen.findByRole('dialog', { name: 'End the assignment to Patrol' });
    const last = within(dialog).getByLabelText(/^Last day/);
    await u.clear(last);
    await u.type(last, '2026-10-01');
    await u.click(within(dialog).getByRole('button', { name: 'End the assignment' }));
    expect(
      await within(dialog).findByText('It starts on Nov 1, 2026: end it on that day or later.'),
    ).toBeInTheDocument();
    expect(mock.end).not.toHaveBeenCalled();
  });

  it('cancels an assignment that has not started, after asking, and keeps it in the history', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    await u.click(within(card('Burglary')).getByRole('button', { name: /^Cancel the assignment/ }));
    const ask = await screen.findByRole('alertdialog', { name: 'Cancel the assignment to Burglary?' });
    expect(ask).toHaveTextContent(
      'It starts on Dec 20, 2026. Cancelled, it never takes effect, and it stays in the history as cancelled.',
    );
    expect(within(ask).getByRole('button', { name: 'Keep it' })).toHaveFocus();
    expect((await axe(ask)).violations).toEqual([]);
    await u.click(within(ask).getByRole('button', { name: 'Cancel the assignment' }));
    await waitFor(() => expect(mock.cancel).toHaveBeenCalledWith('future', 4));
    expect(await screen.findByText('The assignment to Burglary from Dec 20, 2026 is cancelled.')).toBeInTheDocument();
    // The button that opened the question may be gone: the section's heading takes the focus, not the page.
    await waitFor(() => expect(screen.getByRole('heading', { level: 2, name: 'Unit assignments' })).toHaveFocus());
  });

  it('shows a refusal of an end as the server words it, in the dialog', async () => {
    mock.end.mockRejectedValue(
      new ApiProblem(403, {
        title: 'Forbidden',
        status: 403,
        code: 'forbidden',
        detail: 'Nobody changes their own assignments; ask another administrator.',
      }),
    );
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Unit assignments of Zoe Hart' });
    await u.click(within(card('Patrol')).getByRole('button', { name: /^End/ }));
    const dialog = await screen.findByRole('dialog', { name: 'End the assignment to Patrol' });
    await u.click(within(dialog).getByRole('button', { name: 'End the assignment' }));
    expect(
      await within(dialog).findByText('Nobody changes their own assignments; ask another administrator.'),
    ).toBeInTheDocument();
  });

  it('shows one’s own assignments read-only: nobody changes their own', async () => {
    mock.assignments.mockResolvedValue(history.map((a) => ({ ...a, userId: ME })));
    show(ME);
    expect(await screen.findByRole('heading', { level: 1, name: 'Ada Admin' })).toBeInTheDocument();
    await screen.findByRole('list', { name: 'Unit assignments of Ada Admin' });
    expect(screen.getByText('Nobody changes their own assignments: another administrator does.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add an assignment' })).toBeNull();
    expect(
      within(screen.getByRole('list', { name: 'Unit assignments of Ada Admin' })).queryByRole('button'),
    ).toBeNull();
  });

  it('shows no heading until the person is read, so the focus lands on their name', async () => {
    mock.personnel.mockReturnValue(new Promise(() => {}));
    show();
    expect(await screen.findByText('Loading the person…')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 1 })).toBeNull();
  });

  it('links back to the list with inactive accounts for an inactive person', async () => {
    mock.personnel.mockResolvedValue([
      person(P2, 'Zoe Hart', { isActive: false, primaryUnitId: null, primaryUnitName: null }),
    ]);
    show();
    expect(await screen.findByText('Inactive account · No primary unit today')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'All personnel' })).toHaveAttribute(
      'href',
      '/app/admin/personnel?inactive=true',
    );
  });

  it('finds the person whatever the case of the id in the address', async () => {
    const id = 'abcdefab-cdef-4abc-8def-abcdefabcdef';
    mock.personnel.mockResolvedValue([person(id, 'Kim Bell')]);
    mock.assignments.mockResolvedValue([]);
    show(id.toUpperCase());
    expect(await screen.findByRole('heading', { level: 1, name: 'Kim Bell' })).toBeInTheDocument();
  });

  it('says when a person has never been assigned', async () => {
    mock.assignments.mockResolvedValue([]);
    show();
    expect(await screen.findByText('Zoe Hart has never been assigned to a unit.')).toBeInTheDocument();
  });

  it('is "Page not found" for an address that names nobody in the agency, and asks nothing for one that is no id', async () => {
    const { unmount } = show('33333333-3333-4333-8333-333333333333');
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    unmount();
    mock.personnel.mockClear();
    show('not-an-id');
    expect(screen.getByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(mock.personnel).not.toHaveBeenCalled();
    expect(mock.assignments).not.toHaveBeenCalled();
  });

  // Post-MVP item 1: the badge a report copies when it names the person as an officer.
  it('saves and clears the badge or ID number, and shows the server’s refusal', async () => {
    const u = userEvent.setup();
    mock.personnel.mockResolvedValue([person(P2, 'Zoe Hart', { badgeNumber: 'B-12' }), person(ME, 'Ada Admin')]);
    show();
    const badge = await screen.findByRole('textbox', { name: 'Badge or ID number' });
    expect(badge).toHaveValue('B-12');
    const save = screen.getByRole('button', { name: 'Save badge or ID number' });
    expect(save).toBeDisabled();

    await u.clear(badge);
    await u.type(badge, '4471');
    expect(unsavedChanges.any()).toBe(true);
    await u.click(save);
    expect(mock.badge).toHaveBeenCalledWith(P2, '4471');
    expect(await screen.findByText("Zoe Hart's badge or ID number is saved.")).toBeInTheDocument();
    expect(unsavedChanges.any()).toBe(false);

    await u.clear(badge);
    await u.click(screen.getByRole('button', { name: 'Save badge or ID number' }));
    expect(mock.badge).toHaveBeenLastCalledWith(P2, null);

    mock.badge.mockRejectedValueOnce(
      new ApiProblem(422, {
        code: 'personnel.badge.taken',
        detail: 'Badge or ID number 7 is already another person’s in this agency.',
      }),
    );
    await u.type(badge, '7');
    await u.click(screen.getByRole('button', { name: 'Save badge or ID number' }));
    expect(await screen.findByText(/already another person’s in this agency/)).toBeInTheDocument();
  });

  it('shows one’s own badge without a way to change it', async () => {
    mock.personnel.mockResolvedValue([person(P2, 'Zoe Hart'), person(ME, 'Ada Admin', { badgeNumber: '1001' })]);
    show(ME);
    expect(
      await screen.findByText(/Yours is 1001\. Nobody sets their own: another administrator does\./),
    ).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Badge or ID number' })).not.toBeInTheDocument();
  });
});
