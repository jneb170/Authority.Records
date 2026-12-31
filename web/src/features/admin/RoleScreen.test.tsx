// One role's screen (roadmap 1.3R PR 6) mounted with the API replaced: what a save sends and against which version, another
// editor's change kept from being written over (R6), the warning before taking away what the editor could not give back (R19),
// restricted access confirmed (R10), what is new in the default accepted beside unsaved changes (R9), the comparison and the
// reset (R8), and retiring (R5).
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { AgencyRole, PermissionEntry, PermissionHolders, RolePreview, RoleSettings, RoleHolder } from './api';
import { entry, holdersOf, person, preview, role } from './roleTestData';

const mock = vi.hoisted(() => ({
  roles: [] as AgencyRole[],
  rolesError: undefined as unknown,
  catalog: [] as PermissionEntry[],
  settings: { settings: [] } as unknown as RoleSettings,
  holds: ['Admin'],
  /** Those the editor holds for good: only these could give a permission back. */
  forGood: ['Admin'],
  heldBy: [] as RoleHolder[],
  permissions: ['admin.roles'],
  preview: vi.fn<(...args: unknown[]) => Promise<RolePreview>>(),
  holders: vi.fn<(permission: string) => Promise<PermissionHolders>>(),
  save: vi.fn(),
  reset: vi.fn(),
  accept: vi.fn(),
  retire: vi.fn(),
  reinstate: vi.fn(),
  rename: vi.fn(),
  navigate: vi.fn(() => Promise.resolve()),
  notice: undefined as string | undefined,
  shouldBlock: (): boolean => false,
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: mock.holds }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    mock.shouldBlock = shouldBlockFn;
    return { status: 'idle' };
  },
  useNavigate: () => mock.navigate,
  useRouterState: () => mock.notice,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', assignmentEndingNoticeDays: 14 }, error: null }),
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));
vi.mock('./api', async (original) => {
  const api = await original<typeof import('./api')>();
  return {
    ...api,
    // As the app reads it: what is kept of the answer, and for how long, is part of what is tested.
    permissionHoldersQuery: (p: string) => ({ ...api.permissionHoldersQuery(p), queryFn: () => mock.holders(p) }),
    allRolesQuery: {
      queryKey: ['admin', 'roles', 'all'],
      queryFn: () => (mock.rolesError
          ? Promise.reject(mock.rolesError as Error)
          : { roles: mock.roles.map((r) => ({ ...r, heldForGood: mock.forGood.includes(r.name) })) }),
    },
    roleHoldersQuery: (role: string, on: string | null) => ({
      queryKey: ['admin', 'role-holders', role, on],
      queryFn: () => ({ role, displayName: role, isRetired: false, on: on ?? '2026-12-09', holders: mock.heldBy }),
    }),
    permissionCatalogQuery: { queryKey: ['admin', 'permissions'], queryFn: () => mock.catalog },
    roleSettingsQuery: { queryKey: ['admin', 'roles', 'settings'], queryFn: () => mock.settings },
    rolePreviewQuery: (...args: unknown[]) => ({ queryKey: ['preview', ...args], queryFn: () => mock.preview(...args) }),
    setRoleGrants: (...args: unknown[]) => mock.save(...args) as unknown,
    resetRole: (...args: unknown[]) => mock.reset(...args) as unknown,
    acceptRoleDefaults: (...args: unknown[]) => mock.accept(...args) as unknown,
    retireRole: (...args: unknown[]) => mock.retire(...args) as unknown,
    reinstateRole: (...args: unknown[]) => mock.reinstate(...args) as unknown,
    updateRole: (...args: unknown[]) => mock.rename(...args) as unknown,
  };
});

const { RoleScreen } = await import('./RoleScreen');

let client: QueryClient;
function show(key = 'Officer') {
  // What is read stays fresh for 15 seconds, as in the app (main.tsx).
  client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 15_000 } } });
  return render(
    <QueryClientProvider client={client}>
      <RoleScreen roleKey={key} />
    </QueryClientProvider>,
  );
}

const grant = (permission: string, scope = 'agency') => ({ permission, scope });
const everything = { 'admin.roles': 'agency', 'incident.read': 'agency', 'incident.write': 'agency', 'case.read': 'agency' };
const admin = role('Admin', { grants: everything, defaults: everything, lockedPermissions: ['admin.roles'] });
const officer = (over: Parameters<typeof role>[1] = {}) =>
  role('Officer', {
    version: 4,
    isCustomized: true,
    grants: { 'incident.read': 'agency', 'incident.write': 'unit' },
    defaults: { 'incident.read': 'agency', 'incident.write': 'own', 'case.read': 'assigned' },
    ...over,
  });
/** The role as another save left it. */
const savedAs = (next: AgencyRole) => {
  mock.roles = mock.roles.map((r) => (r.name === next.name ? next : r));
};
const box = (name: RegExp) => screen.getByRole('checkbox', { name });
const open = async (u: ReturnType<typeof userEvent.setup>) => {
  await u.click(await screen.findByRole('button', { name: 'Open all' }));
  await screen.findByRole('checkbox', { name: /Do incident\.read/ });
};
const pending = (permission: string, over: Partial<AgencyRole['pending'][number]> = {}) => ({
  permission,
  scope: 'assigned',
  needs: [],
  canAccept: true,
  withoutHolding: false,
  refusal: null,
  ...over,
});

beforeEach(() => {
  mock.holds = ['Admin'];
  mock.forGood = ['Admin'];
  mock.heldBy = [];
  mock.permissions = ['admin.roles'];
  mock.notice = undefined;
  mock.rolesError = undefined;
  mock.roles = [admin, officer()];
  mock.catalog = [
    entry('incident.read'),
    entry('incident.write', { requires: ['incident.read'], scopes: ['own', 'unit', 'agency'] }),
    entry('case.read', { module: 'cases', moduleName: 'Cases', scopes: ['assigned', 'agency'] }),
    entry('sealed.read', { module: 'cases', moduleName: 'Cases', restrictedAccess: true }),
    entry('admin.roles', { module: 'administration', moduleName: 'Administration' }),
  ];
  mock.settings = { settings: [] } as unknown as RoleSettings;
  mock.preview.mockReset().mockResolvedValue(preview());
  mock.holders.mockReset().mockImplementation((p) => Promise.resolve(holdersOf(p, [])));
  for (const f of [mock.save, mock.reset, mock.accept, mock.retire, mock.reinstate, mock.rename])
    f.mockReset().mockResolvedValue({ role: 'Officer', version: 5 });
  mock.navigate.mockClear();
});
// A closing dialog gives the focus back a few frames later: not into the next test.
afterEach(() => new Promise((resolve) => setTimeout(resolve, 60)));

describe('a role’s permissions', () => {
  it('stand by module, closed, with how many the role gives, and pass axe open', async () => {
    const u = userEvent.setup();
    const { container } = show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Officer' })).toBeInTheDocument();
    const summaries = [...container.querySelectorAll('section[aria-labelledby="role-grants"] summary')].map((s) => s.textContent);
    expect(summaries).toEqual(['Incidents2 of 2', 'Cases0 of 2', 'Administration0 of 1']);
    expect(screen.queryByRole('checkbox')).toBeNull();
    await open(u);
    expect(box(/Do incident\.read/)).toBeChecked();
    expect(box(/Do case\.read/)).not.toBeChecked();
    // Marked against the default: another reach, one the default has and the role does not, and restricted access.
    const row = (name: RegExp) => box(name).closest('div[class*="permission"]') as HTMLElement;
    expect(row(/Do incident\.write/)).toHaveTextContent('Default: their own records');
    expect(row(/Do case\.read/)).toHaveTextContent('In the default, not given here');
    expect(row(/Do sealed\.read/)).toHaveTextContent('Restricted access');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('are saved whole, against the version they were read at', async () => {
    const u = userEvent.setup();
    show();
    await open(u);
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    // Ticked, a permission takes the reach the default holds it at, not the widest.
    await u.click(box(/Do case\.read/));
    expect(screen.getByText(/1 change not saved\./)).toBeInTheDocument();
    expect(mock.shouldBlock()).toBe(true);
    mock.save.mockImplementation(() => {
      savedAs(officer({ version: 5, grants: { 'incident.read': 'agency', 'incident.write': 'unit', 'case.read': 'assigned' } }));
      return Promise.resolve({ role: 'Officer', version: 5 });
    });
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    await u.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/Officer is saved\. The change applies now/)).toBeInTheDocument();
    expect(mock.save).toHaveBeenCalledWith('Officer', {
      grants: [grant('case.read', 'assigned'), grant('incident.read'), grant('incident.write', 'unit')],
      expectedVersion: 4,
      confirmRestrictedAccess: false,
    });
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(box(/Do case\.read/)).toBeChecked();
    expect(mock.shouldBlock()).toBe(false);
    // The Save button went: the heading takes the focus, above the notice.
    await waitFor(() => expect(screen.getByRole('heading', { level: 1 })).toHaveFocus());
    // The editor may hold the role: their own permissions are read again.
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['session'] });
    // The administrator holds what was given, so nobody was looked up.
    expect(mock.holders).not.toHaveBeenCalled();
  });

  it('give a permission another reach, say what a permission lacks, and go back with Discard', async () => {
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(screen.getByRole('button', { name: /Reach of incident\.write/ }));
    await u.click(await screen.findByRole('option', { name: 'The whole agency' }));
    await u.click(box(/Do incident\.read/));
    expect(screen.getByText(/2 changes not saved\./)).toBeInTheDocument();
    expect(screen.getByText(/Works only with “Do incident\.read”, which this role does not have\./)).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Discard' }));
    expect(box(/Do incident\.read/)).toBeChecked();
    expect(screen.queryByText(/not saved\./)).toBeNull();
    expect(mock.save).not.toHaveBeenCalled();
  });

  it('keep what the administrator role always holds', async () => {
    const u = userEvent.setup();
    show('Admin');
    await open(u);
    expect(box(/Do admin\.roles/)).toBeDisabled();
    expect(screen.getByText('Always kept')).toBeInTheDocument();
    // Never retired (R5), and the editor holds it.
    expect(screen.queryByRole('button', { name: 'Retire' })).toBeNull();
    expect(screen.getByText(/You hold this role/)).toBeInTheDocument();
  });
});

describe('a save', () => {
  it('offer no permission that another role alone can hold, and say which', async () => {
    mock.catalog = mock.catalog.map((e) => (e.permission === 'sealed.read' ? { ...e, heldOnlyBy: 'Custodian' } : e));
    mock.roles = [...mock.roles, role('Custodian', { displayName: 'Custodian of records', grants: { 'sealed.read': 'agency' } })];
    const u = userEvent.setup();
    const { unmount } = show();
    await open(u);
    expect(box(/Do sealed\.read/)).toBeDisabled();
    expect(screen.getByText('Only Custodian of records can hold it')).toBeInTheDocument();
    unmount();
    show('Custodian');
    await open(u);
    expect(box(/Do sealed\.read/)).toBeEnabled();
    expect(screen.queryByText(/can hold it/)).toBeNull();
  });

  it('is never made over another editor’s change: the newest version is shown first, the changes over it', async () => {
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do case\.read/));
    await u.click(box(/Do sealed\.read/));
    // Somebody else gave it case.read, and took incident.write away.
    savedAs(officer({ version: 9, grants: { 'incident.read': 'agency', 'case.read': 'assigned' } }));
    mock.save.mockRejectedValueOnce(
      new ApiProblem(422, { status: 422, code: 'refused', detail: 'Someone else changed the role meanwhile.' }),
    );
    await u.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Someone else changed the role meanwhile.')).toBeInTheDocument();
    expect(await screen.findByText('Somebody else changed this role meanwhile')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    // What they did already is no change of ours any more.
    expect(screen.getByText(/1 change not saved\./)).toBeInTheDocument();
    expect(box(/Do incident\.write/)).not.toBeChecked();
    await u.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('Officer', {
        grants: [grant('case.read', 'assigned'), grant('incident.read'), grant('sealed.read')],
        expectedVersion: 9,
        confirmRestrictedAccess: false,
      }),
    );
  });

  it('never gives back what somebody else took away meanwhile, where only its reach was changed here', async () => {
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(screen.getByRole('button', { name: /Reach of incident\.write/ }));
    await u.click(await screen.findByRole('option', { name: 'Their own records' }));
    await u.click(box(/Do sealed\.read/));
    savedAs(officer({ version: 9, grants: { 'incident.read': 'agency' } }));
    await client.refetchQueries({ queryKey: ['admin', 'roles', 'all'] });
    await u.click(await screen.findByRole('button', { name: 'Show the newest version' }));
    expect(screen.getByText(/They changed “Do incident\.write” too/)).toBeInTheDocument();
    expect(box(/Do incident\.write/)).not.toBeChecked();
    await u.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('Officer', {
        grants: [grant('incident.read'), grant('sealed.read')],
        expectedVersion: 9,
        confirmRestrictedAccess: false,
      }),
    );
  });

  it('warns before it takes away what the editor could not give back, naming who could', async () => {
    mock.roles = [role('Admin', { grants: { 'admin.roles': 'agency', 'incident.read': 'agency' } }), officer()];
    mock.holders.mockImplementation((p) =>
      Promise.resolve(
        p === 'admin.roles'
          ? holdersOf(p, [person('me', 'Me', { Admin: 'agency' }), person('a', 'Avery Cole', { Admin: 'agency' })])
          : holdersOf(p, [person('a', 'Avery Cole', { Records: 'agency' })]),
      ),
    );
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.write/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Take this away from Officer?' });
    expect(mock.save).not.toHaveBeenCalled();
    expect(await within(ask).findByText(/Avery Cole could give it back\.$/)).toBeInTheDocument();
    expect(within(ask).getByRole('listitem')).toHaveTextContent('Do incident.write (their unit’s records)');
    expect((await axe(ask)).violations).toEqual([]);
    // Cancel keeps the change unsaved.
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(mock.save).not.toHaveBeenCalled();
    await u.click(screen.getByRole('button', { name: 'Save' }));
    await u.click(await screen.findByRole('button', { name: 'Take it away and save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('Officer', {
        grants: [grant('incident.read')],
        expectedVersion: 4,
        confirmRestrictedAccess: false,
      }),
    );
  });

  it('says when the change takes it from the editor too, who holds it through this very role', async () => {
    mock.holds = ['Officer'];
    mock.forGood = ['Officer'];
    mock.roles = [admin, officer()];
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.write/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Take this away from Officer?' });
    expect(within(ask).getByRole('listitem')).toHaveTextContent('You hold it for good only through this role, so this takes it from you too.');
    expect(ask).not.toHaveTextContent('You do not hold');
  });

  it('says so to an editor who holds it only until a date: they could not give it back for good', async () => {
    // Held today, so the page still says a change here is one of theirs, but not for good (R13).
    mock.holds = ['Admin'];
    mock.forGood = [];
    mock.roles = [role('Admin', { grants: { 'admin.roles': 'agency', 'incident.read': 'agency', 'incident.write': 'agency' } }), officer()];
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.write/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Take this away from Officer?' });
    expect(ask).toHaveTextContent('You do not hold it yourself, or only until a date.');
    expect(mock.save).not.toHaveBeenCalled();
  });

  it('lists who holds the role beside it', async () => {
    mock.heldBy = [
      { userId: 'a', displayName: 'Avery Cole', isActive: true, assignmentId: null, startsOn: null, endsOn: null },
    ];
    show();
    const holders = await screen.findByRole('region', { name: 'Who holds it' });
    expect(await within(holders).findByText('Avery Cole')).toBeInTheDocument();
    expect(within(holders).getByText('1 person today')).toBeInTheDocument();
  });

  it('looks up anew who could for each question: the last save may have taken it from them', async () => {
    mock.roles = [role('Admin', { grants: { 'admin.roles': 'agency', 'incident.read': 'agency' } }), officer()];
    let records = [person('a', 'Avery Cole', { Records: 'agency' })];
    mock.holders.mockImplementation((p) =>
      Promise.resolve(holdersOf(p, p === 'admin.roles' ? [person('a', 'Avery Cole', { Admin: 'agency' })] : records)),
    );
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.write/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    let ask = await screen.findByRole('alertdialog');
    expect(await within(ask).findByText(/Avery Cole could give it back\./)).toBeInTheDocument();
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    records = [];
    await u.click(screen.getByRole('button', { name: 'Save' }));
    ask = await screen.findByRole('alertdialog');
    expect(ask).not.toHaveTextContent('Avery Cole');
    expect(await within(ask).findByText(/Nobody else in the agency could\./)).toBeInTheDocument();
  });

  it('says there may be others where the lookup did not hold everybody', async () => {
    mock.roles = [role('Admin', { grants: { 'admin.roles': 'agency', 'incident.read': 'agency' } }), officer()];
    mock.holders.mockImplementation((p) => Promise.resolve(holdersOf(p, [], p === 'admin.roles' ? 0 : 240)));
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.write/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    const ask = await screen.findByRole('alertdialog');
    expect(await within(ask).findByText(/Nobody was found who could .*; there may be others\.$/)).toBeInTheDocument();
    expect(ask).not.toHaveTextContent('Nobody else in the agency');
  });

  it('says that nobody could, and that a Super user’s reset would, only when it is so', async () => {
    mock.roles = [role('Admin', { grants: { 'admin.roles': 'agency' } }), officer()];
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.read/));
    await u.click(box(/Do incident\.write/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Take this away from Officer?' });
    await waitFor(() => {
      const [read, write] = within(ask).getAllByRole('listitem');
      expect(read).toHaveTextContent('A Super user can reset the role to the default, which has it.');
      // The default has it only for one's own records, and the role had more.
      expect(write).toHaveTextContent(/Nobody else in the agency could\.$/);
    });
  });

  it('says that changes to a role somebody else retired meanwhile are dropped, and drops them', async () => {
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do case\.read/));
    savedAs(officer({ version: 9, isRetired: true }));
    await client.refetchQueries({ queryKey: ['admin', 'roles', 'all'] });
    expect(await screen.findByText('Somebody else retired this role meanwhile')).toBeInTheDocument();
    expect(screen.queryByText(/Your changes are kept/)).toBeNull();
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(await screen.findByText('This role is retired')).toBeInTheDocument();
    expect(mock.shouldBlock()).toBe(false);
  });

  it('is asked about when it opens restricted access, and sent again confirmed', async () => {
    mock.save.mockRejectedValueOnce(
      new ApiProblem(422, {
        status: 422,
        code: 'confirmation-required',
        opens: [{ permission: 'sealed.read', area: 'Cases', description: 'Open sealed records' }],
      }),
    );
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do sealed\.read/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    expect(within(ask).getByRole('listitem')).toHaveTextContent('Cases: Open sealed records');
    await u.click(within(ask).getByRole('button', { name: 'Give the access' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('Officer', expect.objectContaining({ confirmRestrictedAccess: true })),
    );
    expect(await screen.findByText(/Officer is saved\./)).toBeInTheDocument();
  });

  it('refused keeps the changes, with the reason as the server words it', async () => {
    mock.save.mockRejectedValue(
      new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You may give only what you hold: sealed.read.' }),
    );
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do sealed\.read/));
    await u.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('You may give only what you hold: sealed.read.')).toBeInTheDocument();
    expect(box(/Do sealed\.read/)).toBeChecked();
    expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
  });
});

describe('what is new in the default', () => {
  it('is accepted beside unsaved changes, which stay, over the role as the acceptance left it', async () => {
    mock.roles = [admin, officer({ pending: [pending('case.read')] })];
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do sealed\.read/));
    // A save would take it off the list, and says so.
    expect(screen.getByText(/Accept what is new in the default first/)).toBeInTheDocument();
    mock.accept.mockImplementation(() => {
      savedAs(officer({ version: 5, grants: { 'incident.read': 'agency', 'incident.write': 'unit', 'case.read': 'assigned' } }));
      return Promise.resolve({ role: 'Officer', version: 5 });
    });
    await u.click(screen.getByRole('button', { name: 'Accept “Do case.read”' }));
    expect(await screen.findByText('Officer now has “Do case.read”.')).toBeInTheDocument();
    expect(mock.accept).toHaveBeenCalledWith('Officer', {
      permissions: ['case.read'],
      expectedVersion: 4,
      confirmRestrictedAccess: false,
    });
    expect(screen.queryByText('Somebody else changed this role meanwhile')).toBeNull();
    expect(screen.getByText(/1 change not saved\./)).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('Officer', {
        grants: [grant('case.read', 'assigned'), grant('incident.read'), grant('incident.write', 'unit'), grant('sealed.read')],
        expectedVersion: 5,
        confirmRestrictedAccess: false,
      }),
    );
  });

  it('carries no unsaved change over somebody else’s save that landed beside it, unseen', async () => {
    mock.roles = [admin, officer({ pending: [pending('case.read')] })];
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.write/));
    // Accepted as version 5; by the time the role is read again, somebody else saved version 6.
    mock.accept.mockImplementation(() => {
      savedAs(officer({ version: 6, grants: { 'incident.read': 'agency', 'incident.write': 'agency', 'case.read': 'assigned' } }));
      return Promise.resolve({ role: 'Officer', version: 5 });
    });
    await u.click(screen.getByRole('button', { name: 'Accept “Do case.read”' }));
    expect(await screen.findByText('Somebody else changed this role meanwhile')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(screen.getByText(/They changed “Do incident\.write” too/)).toBeInTheDocument();
  });

  it('is accepted with what it needs, says when the editor does not hold it, and why one cannot be', async () => {
    mock.roles = [
      admin,
      officer({
        pending: [
          pending('case.read', { needs: ['admin.roles'], withoutHolding: true }),
          pending('admin.roles'),
          pending('sealed.read', { canAccept: false, refusal: 'It is restricted access, which you do not hold.' }),
        ],
      }),
    ];
    const u = userEvent.setup();
    show();
    const section = await screen.findByRole('region', { name: 'New in the default' });
    expect(section).toHaveTextContent('Accepted together with “Do admin.roles”.');
    expect(section).toHaveTextContent('You do not hold it yourself, or not as widely. You may accept it as the default’s own');
    expect(section).toHaveTextContent('You cannot accept it. It is restricted access, which you do not hold.');
    expect(within(section).queryByRole('button', { name: /sealed/ })).toBeNull();
    await u.click(within(section).getByRole('button', { name: 'Accept “Do case.read”' }));
    await waitFor(() =>
      expect(mock.accept).toHaveBeenCalledWith('Officer', expect.objectContaining({ permissions: ['case.read', 'admin.roles'] })),
    );
    expect(within(section).getByRole('button', { name: 'Accept the 2 you can' })).toBeInTheDocument();
  });
});

describe('the comparison with the default', () => {
  it('lists what was added, taken away and given another reach, and resets after asking', async () => {
    mock.roles = [
      role('Admin', { grants: { ...everything, 'sealed.read': 'agency' } }),
      officer({ grants: { 'incident.read': 'agency', 'incident.write': 'unit', 'sealed.read': 'agency' } }),
    ];
    const u = userEvent.setup();
    show();
    const section = await screen.findByRole('region', { name: 'Compared with the default' });
    expect(within(section).getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      'Do sealed.read',
      'Do case.read (records assigned to them)',
      'Do incident.write: their unit’s records, not their own records',
    ]);
    await u.click(within(section).getByRole('button', { name: 'Reset to the default' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Reset Officer to the default?' });
    expect(ask).toHaveTextContent('It gets' + 'Do case.read (records assigned to them)');
    expect(ask).toHaveTextContent('It loses' + 'Do sealed.read');
    // The administrator holds all of it: nothing they could not give back.
    expect(ask).not.toHaveTextContent('could not give');
    await u.click(within(ask).getByRole('button', { name: 'Reset' }));
    await waitFor(() =>
      expect(mock.reset).toHaveBeenCalledWith('Officer', { expectedVersion: 4, confirmRestrictedAccess: false }),
    );
    expect(await screen.findByText('Officer follows the default again.')).toBeInTheDocument();
  });

  it('warns before a reset that takes away what the editor could not give back', async () => {
    mock.roles = [
      role('Admin', { grants: everything }),
      officer({ grants: { 'incident.read': 'agency', 'sealed.read': 'agency' } }),
    ];
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Reset to the default' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Reset Officer to the default?' });
    expect(ask).toHaveTextContent('You could not give this permission back to the role:');
    expect(ask).toHaveTextContent('You do not hold it yourself, or only until a date.');
    expect(await within(ask).findByText(/Nobody else in the agency could\.$/)).toBeInTheDocument();
  });

  it('closes the question when somebody else changes the role, which it no longer tells the truth of', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Reset to the default' }));
    await screen.findByRole('alertdialog', { name: 'Reset Officer to the default?' });
    savedAs(officer({ version: 9, grants: { 'incident.read': 'agency', 'sealed.read': 'agency' } }));
    await client.refetchQueries({ queryKey: ['admin', 'roles', 'all'] });
    expect(await screen.findByText(/It was not reset\. This is the role as they left it\./)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(mock.reset).not.toHaveBeenCalled();
    // Asked again, it says what is so now: sealed.read, which this administrator could not give back.
    await u.click(screen.getByRole('button', { name: 'Reset to the default' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Reset Officer to the default?' });
    expect(ask).toHaveTextContent('You could not give this permission back to the role:');
    await u.click(within(ask).getByRole('button', { name: 'Reset' }));
    await waitFor(() =>
      expect(mock.reset).toHaveBeenCalledWith('Officer', { expectedVersion: 9, confirmRestrictedAccess: false }),
    );
  });

  it('asks nothing of a role somebody else changed while changes are not saved, until their version is shown', async () => {
    mock.roles = [admin, officer({ pending: [pending('case.read')] })];
    const u = userEvent.setup();
    show();
    await open(u);
    await u.click(box(/Do incident\.write/));
    savedAs(officer({ version: 9, pending: [pending('case.read')] }));
    await client.refetchQueries({ queryKey: ['admin', 'roles', 'all'] });
    await screen.findByText('Somebody else changed this role meanwhile');
    // Each would be asked about, or sent against, a version that is no longer the role's.
    for (const name of ['Retire', 'Reset to the default', 'Accept “Do case.read”', 'Save'])
      expect(screen.getByRole('button', { name })).toBeDisabled();
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    await u.click(screen.getByRole('button', { name: 'Retire' }));
    expect(await screen.findByRole('alertdialog', { name: 'Retire Officer?' })).toBeInTheDocument();
  });

  it('says a role follows the default, and compares a role of the agency’s own with the one it was made from', async () => {
    mock.roles = [
      officer({ isCustomized: false, grants: { 'case.read': 'assigned' }, defaults: { 'case.read': 'assigned' } }),
      role('custom-aaaaaaaaaaaa', { displayName: 'Reserve', kind: 'Custom', basedOn: 'Officer', isCustomized: true }),
      role('custom-bbbbbbbbbbbb', { displayName: 'Empty', kind: 'Custom', isCustomized: true }),
    ];
    const { unmount } = show();
    const follows = await screen.findByRole('region', { name: 'Compared with the default' });
    expect(follows).toHaveTextContent('This role follows the default');
    expect(within(follows).queryByRole('button')).toBeNull();
    unmount();
    const second = show('custom-aaaaaaaaaaaa');
    expect(await screen.findByRole('region', { name: 'Compared with the default of Officer' })).toHaveTextContent(
      'It gives what the default gives.',
    );
    second.unmount();
    show('custom-bbbbbbbbbbbb');
    await screen.findByRole('heading', { level: 1, name: 'Empty' });
    expect(screen.queryByRole('region', { name: /Compared/ })).toBeNull();
  });
});

describe('the role itself', () => {
  it('is "Page not found" for a key the agency does not have', async () => {
    show('custom-zzzzzzzzzzzz');
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  });

  it('says why it could not be read', async () => {
    mock.rolesError = new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You lack admin.roles.' });
    show();
    expect(await screen.findByRole('alert')).toHaveTextContent('You lack admin.roles.');
  });

  it('is retired after asking, with the server’s refusal while somebody holds it', async () => {
    mock.retire.mockRejectedValueOnce(
      new ApiProblem(422, { status: 422, code: 'role-in-use', detail: 'Held by Avery Cole and 2 more.' }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Retire' }));
    await u.click(
      within(await screen.findByRole('alertdialog', { name: 'Retire Officer?' })).getByRole('button', { name: 'Retire' }),
    );
    expect(await screen.findByText('Held by Avery Cole and 2 more.')).toBeInTheDocument();
    expect(mock.retire).toHaveBeenCalledWith('Officer', { expectedVersion: 4 });
  });

  it('shows a retired role without its editor, and reinstates it', async () => {
    mock.roles = [admin, officer({ isRetired: true, pending: [pending('case.read')] })];
    const u = userEvent.setup();
    show();
    expect(await screen.findByText('This role is retired')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Permissions' })).toBeNull();
    expect(screen.queryByRole('region', { name: 'New in the default' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Reset to the default' })).toBeNull();
    await u.click(screen.getByRole('button', { name: 'Reinstate' }));
    await waitFor(() =>
      expect(mock.reinstate).toHaveBeenCalledWith('Officer', { expectedVersion: 4, confirmRestrictedAccess: false }),
    );
    expect(await screen.findByText('Officer is reinstated, with what it granted before.')).toBeInTheDocument();
  });

  it('takes a name and description, an empty name on a standard role putting back its own', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Name and description' }));
    const dialog = await screen.findByRole('dialog', { name: 'Name and description of Officer' });
    const name = within(dialog).getByRole('textbox', { name: /Name/ });
    expect(name).toHaveFocus();
    await u.clear(name);
    await u.type(name, 'D');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(within(dialog).getByText('Must be 2 characters or more.')).toBeInTheDocument();
    expect(mock.rename).not.toHaveBeenCalled();
    await u.clear(name);
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.rename).toHaveBeenCalledWith('Officer', {
        name: null,
        description: 'What Officer is for.',
        expectedVersion: 4,
      }),
    );
    expect(await screen.findByText('The name and description are saved.')).toBeInTheDocument();
  });

  it('never writes over a name somebody else gave it meanwhile, unseen', async () => {
    mock.rename.mockRejectedValueOnce(
      new ApiProblem(422, { status: 422, code: 'refused', detail: 'Someone else changed the role meanwhile.' }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Name and description' }));
    const dialog = await screen.findByRole('dialog', { name: 'Name and description of Officer' });
    const name = within(dialog).getByRole('textbox', { name: /Name/ });
    await u.clear(name);
    await u.type(name, 'Street officer');
    savedAs(officer({ version: 9, displayName: 'Patrol' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Somebody else changed these meanwhile')).toBeInTheDocument();
    expect(dialog).toHaveTextContent('The name is now “Patrol”');
    expect(within(dialog).getByRole('button', { name: 'Save' })).toBeDisabled();
    await u.click(within(dialog).getByRole('button', { name: 'Keep what I entered' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.rename).toHaveBeenLastCalledWith('Officer', {
        name: 'Street officer',
        description: 'What Officer is for.',
        expectedVersion: 9,
      }),
    );
  });

  it('says once that it was just made, and takes that out of the address’s state', async () => {
    mock.notice = 'Officer is made.';
    show();
    expect(await screen.findByText('Officer is made.')).toBeInTheDocument();
    expect(mock.navigate).toHaveBeenCalledWith({
      to: '/admin/roles/$role',
      params: { role: 'Officer' },
      state: {},
      replace: true,
    });
  });

  it('says what an administrator should know about who holds the role, as the list does', async () => {
    mock.roles = [admin, officer({ notice: 'Nobody in this agency holds the role.' })];
    show();
    expect(await screen.findByText('Nobody in this agency holds the role.')).toBeInTheDocument();
  });

  it('warns of a starting screen the role does not open', async () => {
    mock.settings = {
      settings: [
        {
          title: 'Starting screen',
          choices: [{ code: 'Cases', label: 'Cases' }],
          roles: [{ role: 'Officer', ownValue: 'Cases', canOpen: false }],
        },
      ],
    } as unknown as RoleSettings;
    show();
    expect(await screen.findByText('A setting of this role is passed over')).toBeInTheDocument();
    expect(screen.getByText(/Starting screen \(Cases\)/)).toBeInTheDocument();
  });
});
