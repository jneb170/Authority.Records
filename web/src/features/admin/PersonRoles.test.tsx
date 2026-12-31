// The person screen's sections of PR 7, mounted with the API replaced: the roles with their days and who gave them, whether the person
// is agency personnel, and what they may do, each for the reader it is for (R23), from the read that reader may make. The unit
// assignments and the badge number are PersonScreen.test.tsx's.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { EffectiveAccess, EffectivePermission, PersonRoles, Personnel, Reader, RoleAssignment } from './api';

const ZOE = '22222222-2222-4222-8222-222222222222';
const ME = '99999999-9999-4999-8999-999999999999';

const mock = vi.hoisted(() => ({
  person: vi.fn<(userId: string) => Promise<Personnel>>(),
  roles: vi.fn<(userId: string, reader: Reader) => Promise<PersonRoles>>(),
  access: vi.fn<(userId: string, reader: Reader) => Promise<EffectiveAccess>>(),
  permissions: [] as string[],
  noticeDays: 14,
  settingsError: undefined as unknown,
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: ME, permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, search }: { children: ReactNode; to: string; search?: { inactive?: boolean } }) => (
    <a href={`/app${to}${search?.inactive ? '?inactive=true' : ''}`}>{children}</a>
  ),
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () =>
    mock.settingsError
      ? { data: undefined, error: mock.settingsError, isFetched: true }
      : { data: { timeZoneId: 'America/Chicago', assignmentEndingNoticeDays: mock.noticeDays }, error: null },
}));
vi.mock('./api', async (original) => {
  const api = await original<typeof import('./api')>();
  return {
    ...api,
    personQuery: (id: string) => ({ ...api.personQuery(id), queryFn: () => mock.person(id) }),
    personRolesQuery: (id: string, reader: Reader) => ({
      ...api.personRolesQuery(id, reader),
      queryFn: () => mock.roles(id, reader),
    }),
    personAccessQuery: (id: string, reader: Reader) => ({
      ...api.personAccessQuery(id, reader),
      queryFn: () => mock.access(id, reader),
    }),
    userAssignmentsQuery: (id: string) => ({ ...api.userAssignmentsQuery(id), queryFn: () => [] }),
  };
});

const { PersonScreen } = await import('./PersonScreen');

const notFound = () => new ApiProblem(404, { status: 404, code: 'not-found', detail: 'User not found.' });

const given = (id: string, displayName: string, over: Partial<RoleAssignment> = {}): RoleAssignment => ({
  id,
  role: displayName,
  displayName,
  isInactive: false,
  startsOn: '2026-12-01',
  endsOn: null,
  state: 'Current',
  assignedBy: 'Ada Admin',
  // Late on Nov 30 in Chicago, though Dec 1 already in UTC.
  assignedAtUtc: '2026-12-01T03:00:00',
  changedBy: null,
  changedAtUtc: null,
  version: 1,
  ...over,
});

const rolesOf = (over: Partial<PersonRoles> = {}): PersonRoles => ({
  userId: ZOE,
  displayName: 'Zoe Hart',
  isActive: true,
  hasHomeAgency: true,
  isProtectedDemoAccount: false,
  affiliation: null,
  today: '2026-12-09',
  standingRoles: [{ role: 'Officer', displayName: 'Patrol officer', isRetired: false }],
  assignments: [],
  ...over,
});

const row = (over: Partial<Personnel> = {}): Personnel => ({
  userId: ZOE,
  displayName: 'Zoe Hart',
  email: null,
  isActive: true,
  roles: [],
  primaryUnitId: 'patrol',
  primaryUnitName: 'Patrol',
  unitEndsOn: null,
  roleEndsOn: null,
  ...over,
});

const permission = (name: string, over: Partial<EffectivePermission> = {}): EffectivePermission => ({
  permission: name,
  area: 'Incidents',
  description: `Do ${name}`,
  module: 'incidents',
  moduleName: 'Incidents',
  scope: 'agency',
  effectiveScope: 'agency',
  fromRoles: [{ role: 'Officer', displayName: 'Patrol officer', scope: 'agency', startsOn: null, endsOn: null }],
  laterRoles: [],
  inEffect: true,
  notInEffect: null,
  note: null,
  throughUnits: [],
  ...over,
});

const accessOf = (over: Partial<EffectiveAccess> = {}): EffectiveAccess => ({
  userId: ZOE,
  displayName: 'Zoe Hart',
  isActive: true,
  hasHomeAgency: true,
  roles: ['Officer'],
  heldRoles: [],
  units: [{ unitId: 'patrol', name: 'Patrol', isPrimary: true, supervises: false }],
  scopesByUnit: true,
  permissions: [permission('incident.read')],
  jurisdictionPowers: [],
  affiliation: null,
  ...over,
});

const newClient = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });

function show(userId = ZOE, client = newClient()) {
  return render(
    <QueryClientProvider client={client}>
      <PersonScreen userId={userId} />
    </QueryClientProvider>,
  );
}

const section = (name: string) => screen.findByRole('region', { name });
const held = async () =>
  within(await screen.findByRole('list', { name: 'Roles of Zoe Hart' })).getAllByRole('listitem');

beforeEach(() => {
  mock.permissions = ['admin.users'];
  mock.noticeDays = 14;
  mock.settingsError = undefined;
  mock.person.mockReset().mockResolvedValue(row());
  mock.roles.mockReset().mockResolvedValue(rolesOf());
  mock.access.mockReset().mockResolvedValue(accessOf());
});

describe('the roles of a person', () => {
  it('are the standing ones, then those given for dates with their days and who gave them, and pass axe', async () => {
    mock.roles.mockResolvedValue(
      rolesOf({
        assignments: [
          given('later', 'Auditor', { state: 'Upcoming', startsOn: '2027-01-04', endsOn: '2027-01-08' }),
          given('now', 'Reserve officer', { endsOn: '2026-12-15' }),
        ],
      }),
    );
    const { container } = show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Zoe Hart' })).toBeInTheDocument();
    const [standing, now, later, ...rest] = await held();
    expect(rest).toEqual([]);
    expect(standing).toHaveTextContent('Patrol officer');
    expect(standing).toHaveTextContent('For good, in every agency of theirs. Changed on Users.');
    expect(now).toHaveTextContent('Reserve officer');
    expect(now).toHaveTextContent('Current · Dec 1, 2026 to Dec 15, 2026 ends in 6 days');
    // The day in the agency's zone, not in UTC.
    expect(now).toHaveTextContent('Given by Ada Admin on Nov 30, 2026.');
    expect(later).toHaveTextContent('Starts later · Jan 4, 2027 to Jan 8, 2027');
    expect(later).not.toHaveTextContent('ends in');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('keep a role given for dates beside the same one held for good', async () => {
    mock.roles.mockResolvedValue(
      rolesOf({ assignments: [given('same', 'Patrol officer', { role: 'Officer', endsOn: '2027-06-30' })] }),
    );
    show();
    expect((await held()).map((li) => within(li).getByRole('heading').textContent)).toEqual([
      'Patrol officer',
      'Patrol officer',
    ]);
  });

  it('fold what is over, with who revoked or cancelled it', async () => {
    const u = userEvent.setup();
    mock.roles.mockResolvedValue(
      rolesOf({
        assignments: [
          given('revoked', 'Reserve officer', {
            state: 'Revoked',
            endsOn: '2026-12-05',
            changedBy: 'Dana Lee',
            changedAtUtc: '2026-12-05T18:00:00',
          }),
          given('ended', 'Auditor', { state: 'Ended', startsOn: '2026-03-01', endsOn: '2026-03-31', assignedBy: null }),
        ],
      }),
    );
    show();
    expect(await held()).toHaveLength(1);
    expect(screen.queryByText(/Dana Lee/)).toBeNull();
    await u.click(screen.getByText('2 roles that are over'));
    const past = within(await screen.findByRole('list', { name: /2 roles that are over/ })).getAllByRole('listitem');
    expect(past[0]).toHaveTextContent('Revoked · Dec 1, 2026 to Dec 5, 2026');
    expect(past[0]).toHaveTextContent('Revoked by Dana Lee on Dec 5, 2026.');
    expect(past[1]).toHaveTextContent('Ended · Mar 1, 2026 to Mar 31, 2026');
    expect(past[1]).toHaveTextContent('Given by somebody no longer named');
    // What is over is not about to end.
    expect(past[1]).not.toHaveTextContent('ends');
  });

  it('say when a role gives nothing any more, and when there is none', async () => {
    mock.roles.mockResolvedValue(
      rolesOf({
        standingRoles: [],
        assignments: [given('retired', 'Old role', { isInactive: true })],
      }),
    );
    const { unmount } = show();
    expect((await held())[0]).toHaveTextContent('The agency has retired this role: it gives nothing now.');
    unmount();
    mock.roles.mockResolvedValue(rolesOf({ standingRoles: [] }));
    show();
    expect(await screen.findByText('Zoe Hart holds no role in this agency.')).toBeInTheDocument();
  });

  it('mark no ending where the agency gives 0 days', async () => {
    mock.noticeDays = 0;
    mock.roles.mockResolvedValue(rolesOf({ assignments: [given('now', 'Reserve officer', { endsOn: '2026-12-09' })] }));
    show();
    expect((await held())[1]).not.toHaveTextContent('ends today');
  });
});

describe('a role that may not read the agency’s settings (config.read)', () => {
  beforeEach(() => {
    mock.settingsError = new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You need config.read.' });
    mock.roles.mockResolvedValue(
      rolesOf({
        assignments: [
          given('now', 'Reserve officer', {
            endsOn: '2026-12-10',
            changedBy: 'Dana Lee',
            changedAtUtc: '2026-12-05T18:00:00',
          }),
        ],
      }),
    );
  });

  it('still shows whoever reviews access the roles, without the days that need the agency’s zone', async () => {
    mock.permissions = ['audit.read'];
    show();
    const dated = (await held())[1];
    expect(dated).toHaveTextContent('Current · Dec 1, 2026 to Dec 10, 2026');
    expect(dated).toHaveTextContent('Given by Ada Admin. Last day set by Dana Lee.');
    // Another zone's day would be a wrong one, and a missing mark is said to be missing.
    expect(dated).not.toHaveTextContent('Nov 30');
    expect(dated).not.toHaveTextContent('ends tomorrow');
    expect(await section('Roles')).toHaveTextContent(
      'The agency’s settings could not be read, so the days these were given on and which end soon are not shown.',
    );
    expect(screen.queryByText('You need config.read.')).toBeNull();
  });

  it('still changes them, where the server lets its holder', async () => {
    show();
    const dated = (await held())[1] as HTMLElement;
    expect(screen.getByRole('button', { name: 'Give a role' })).toBeInTheDocument();
    expect(within(dated).getByRole('button', { name: /^Revoke now/ })).toBeInTheDocument();
    expect(within(dated).getByRole('button', { name: /^End sooner/ })).toBeInTheDocument();
  });
});

describe('who reads what', () => {
  it('shows whoever manages the structure the units and the badge number, and asks for no roles', async () => {
    mock.permissions = ['admin.org', 'config.read'];
    show();
    expect(await section('Unit assignments')).toBeInTheDocument();
    expect(await section('Badge or ID number')).toBeInTheDocument();
    for (const name of ['Roles', 'Agency personnel', 'What they may do today'])
      expect(screen.queryByRole('region', { name })).toBeNull();
    expect(mock.roles).not.toHaveBeenCalled();
    expect(screen.getByRole('link', { name: 'All personnel' })).toHaveAttribute('href', '/app/admin/personnel');
  });

  it('shows whoever manages users the roles and the marker, named by that read, with the way back to Users', async () => {
    show();
    expect(await section('Agency personnel')).toHaveTextContent('Not said yet');
    for (const name of ['Unit assignments', 'Badge or ID number', 'What they may do today'])
      expect(screen.queryByRole('region', { name })).toBeNull();
    expect(mock.person).not.toHaveBeenCalled();
    expect(mock.roles.mock.calls).toEqual([[ZOE, 'manager']]);
    expect(screen.getByRole('link', { name: 'All users' })).toHaveAttribute('href', '/app/admin/users');
  });

  it('shows whoever reviews access the same from the review, with nothing to change', async () => {
    mock.permissions = ['audit.read'];
    mock.roles.mockResolvedValue(rolesOf({ affiliation: 'NonAgency', isActive: false }));
    show();
    expect(await section('Agency personnel')).toHaveTextContent('Not agency personnel');
    expect((await held())[0]).not.toHaveTextContent('Changed on');
    expect(mock.roles.mock.calls).toEqual([[ZOE, 'reviewer']]);
    expect(screen.getByText('Inactive account')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'All personnel' })).toHaveAttribute(
      'href',
      '/app/admin/personnel?inactive=true',
    );
  });

  it('says who manages a jurisdiction administrator, and shows their roles from the review to who may read it', async () => {
    mock.permissions = ['admin.org', 'admin.users', 'audit.read'];
    mock.person.mockResolvedValue(row({ hasHomeAgency: false }));
    mock.roles.mockImplementation((_, reader) =>
      reader === 'manager'
        ? Promise.reject(notFound())
        : Promise.resolve(
            rolesOf({
              hasHomeAgency: false,
              standingRoles: [{ role: 'Admin', displayName: 'Administrator', isRetired: false }],
            }),
          ),
    );
    show();
    expect(await section('Roles')).toHaveTextContent(
      'A jurisdiction administrator, whose roles only a Super user manages.',
    );
    expect((await held())[0]).toHaveTextContent('Administrator');
    expect((await held())[0]).not.toHaveTextContent('Changed on');
    expect(await section('Agency personnel')).toHaveTextContent('Jurisdiction administrator');
  });

  it('says the same without the roles to a reader who may not review them', async () => {
    mock.permissions = ['admin.org', 'admin.users'];
    mock.person.mockResolvedValue(row({ hasHomeAgency: false }));
    mock.roles.mockRejectedValue(notFound());
    show();
    await waitFor(async () =>
      expect(await section('Roles')).toHaveTextContent(
        'A jurisdiction administrator, whose roles only a Super user manages.',
      ),
    );
    expect(await section('Roles')).not.toHaveTextContent('Loading');
    expect(screen.queryByRole('region', { name: 'Agency personnel' })).toBeNull();
    expect(mock.roles).toHaveBeenCalledTimes(1);
  });

  it('does not wait for roles the reader is not to manage and may not review', async () => {
    mock.permissions = ['admin.org', 'admin.users'];
    mock.roles.mockRejectedValue(notFound());
    show();
    await waitFor(async () =>
      expect(await section('Roles')).toHaveTextContent('You do not manage this person’s roles.'),
    );
    expect(screen.queryByText('Loading the roles…')).toBeNull();
  });

  it('shows a demo account the structure’s list leaves out, with why its roles stay', async () => {
    mock.permissions = ['admin.org', 'admin.users'];
    mock.person.mockRejectedValue(notFound());
    mock.roles.mockResolvedValue(rolesOf({ isProtectedDemoAccount: true }));
    show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Zoe Hart' })).toBeInTheDocument();
    expect(await section('Roles')).toHaveTextContent('A demo account keeps its roles while the demo is on.');
    expect((await held())[0]).not.toHaveTextContent('Changed on');
    expect(screen.queryByRole('region', { name: 'Unit assignments' })).toBeNull();
  });

  it('says on one’s own page that another administrator changes one’s roles', async () => {
    mock.roles.mockResolvedValue(rolesOf({ userId: ME }));
    // As an address may write an id.
    show(ME.toUpperCase());
    expect(await section('Roles')).toHaveTextContent('Nobody changes their own roles: another administrator does.');
    expect((await held())[0]).not.toHaveTextContent('Changed on');
    expect(mock.roles.mock.calls).toEqual([[ME, 'manager']]);
  });

  it('says on a jurisdiction administrator’s own page that a Super user does, and that nobody marks them', async () => {
    mock.permissions = ['admin.users', 'audit.read'];
    mock.roles.mockImplementation((_, reader) =>
      reader === 'manager'
        ? Promise.reject(notFound())
        : Promise.resolve(rolesOf({ userId: ME, hasHomeAgency: false })),
    );
    show(ME);
    expect(await section('Roles')).toHaveTextContent(
      'A jurisdiction administrator, whose roles only a Super user manages.',
    );
    expect(await section('Agency personnel')).toHaveTextContent('Jurisdiction administrator');
    expect(document.body).not.toHaveTextContent('another administrator does');
  });

  it('keeps the roles when a later read of them fails, and says that they may have changed', async () => {
    const client = newClient();
    show(ZOE, client);
    await held();
    mock.roles.mockRejectedValue(
      new ApiProblem(503, { status: 503, code: 'audit-unavailable', detail: 'The audit log cannot be written.' }),
    );
    await client.invalidateQueries({ queryKey: ['admin', 'personnel'] });
    expect(await screen.findByText('Could not read the roles again, so they may have changed')).toBeInTheDocument();
    expect(screen.getByText('The audit log cannot be written.')).toBeInTheDocument();
    expect(await held()).toHaveLength(1);
  });

  it('is a page that does not exist once every read says so, and not before', async () => {
    mock.permissions = ['admin.org', 'admin.users', 'audit.read'];
    mock.person.mockRejectedValue(notFound());
    mock.roles.mockRejectedValue(notFound());
    show();
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(mock.roles.mock.calls.map(([, reader]) => reader)).toEqual(['manager', 'reviewer']);
  });

  it('says that the access review leaves somebody out, and does not wait for roles that never come', async () => {
    mock.permissions = ['admin.org', 'audit.read'];
    mock.roles.mockRejectedValue(notFound());
    show();
    await waitFor(async () =>
      expect(await section('Roles')).toHaveTextContent(
        'The access review does not cover this person, so their roles are not shown.',
      ),
    );
    expect(screen.queryByText('Loading the roles…')).toBeNull();
  });

  it('says that the unit assignments could not be read, instead of leaving them out', async () => {
    mock.permissions = ['admin.org', 'admin.users'];
    mock.person.mockRejectedValue(
      new ApiProblem(503, { status: 503, code: 'audit-unavailable', detail: 'The audit log cannot be written.' }),
    );
    show();
    expect(await section('Roles')).toBeInTheDocument();
    expect(await screen.findByText('Could not load their unit assignments and badge number')).toBeInTheDocument();
    expect(screen.getByText('The audit log cannot be written.')).toBeInTheDocument();
  });

  it('shows a failure as the server words it, never as nobody', async () => {
    mock.roles.mockRejectedValue(
      new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You need admin.users.' }),
    );
    show();
    expect(await screen.findByText('You need admin.users.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Page not found' })).toBeNull();
  });
});

describe('what a person may do today', () => {
  const open = async () => {
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Show what Zoe Hart may do today' }));
    return u;
  };

  it('is asked of the server only once it is opened: the audit log has a row for each look', async () => {
    mock.permissions = ['admin.users', 'admin.roles'];
    show();
    await section('What they may do today');
    expect(mock.access).not.toHaveBeenCalled();
    const u = await open();
    expect(await screen.findByText(/^1 permission in effect\. In Patrol today\.$/)).toBeInTheDocument();
    // Closed and opened again, it is the same look.
    await u.click(screen.getByRole('button', { name: 'Hide what Zoe Hart may do today' }));
    await open();
    expect(mock.access.mock.calls).toEqual([[ZOE, 'manager']]);
  });

  it('says it is not shown for an account the answer leaves out, as the demo’s shared one', async () => {
    mock.permissions = ['admin.users', 'admin.roles'];
    mock.access.mockRejectedValue(new ApiProblem(404, { status: 404, code: 'not-found', detail: 'User not found.' }));
    show();
    await open();
    expect(await screen.findByText('What this person may do is not shown here.')).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent('User not found.');
  });

  it('is asked again on the next visit to the page: a role or a module may have changed on another screen', async () => {
    mock.permissions = ['admin.users', 'admin.roles'];
    const client = newClient();
    const { unmount } = show(ZOE, client);
    await open();
    await screen.findByText(/^1 permission in effect/);
    unmount();
    // Dropped as soon as nobody shows it, on a timer of no length.
    await waitFor(() => expect(client.getQueryCache().findAll({ queryKey: ['admin', 'person-access'] })).toEqual([]));
    show(ZOE, client);
    await open();
    await waitFor(() => expect(mock.access).toHaveBeenCalledTimes(2));
  });

  it('says for each permission how far it reaches, through which roles, what is to come, and what is not in effect and why', async () => {
    mock.permissions = ['audit.read'];
    mock.access.mockResolvedValue(
      accessOf({
        permissions: [
          permission('incident.read', {
            effectiveScope: 'unit',
            throughUnits: ['patrol'],
            fromRoles: [
              { role: 'Officer', displayName: 'Patrol officer', scope: 'own', startsOn: null, endsOn: null },
              { role: 'custom-1', displayName: 'Reserve', scope: 'unit', startsOn: '2026-12-01', endsOn: '2026-12-15' },
            ],
          }),
          permission('incident.write', {
            inEffect: false,
            effectiveScope: null,
            notInEffect: 'module-switched-off',
            note: 'Incidents is switched off for this agency.',
          }),
          permission('case.read', {
            module: 'cases',
            moduleName: 'Cases',
            inEffect: false,
            effectiveScope: null,
            fromRoles: [],
            laterRoles: [
              {
                role: 'Supervisor',
                displayName: 'Supervisor',
                scope: 'agency',
                startsOn: '2027-01-04',
                endsOn: '2027-01-08',
              },
            ],
            notInEffect: 'not-started',
            note: 'It comes with a role assigned from 2027-01-04.',
          }),
        ],
      }),
    );
    const { container } = show();
    const u = await open();
    expect(await screen.findByText(/^1 permission in effect, 2 not\./)).toBeInTheDocument();
    expect(mock.access.mock.calls).toEqual([[ZOE, 'reviewer']]);
    await u.click(screen.getByRole('button', { name: 'Open all' }));
    const [read, write] = within(await screen.findByRole('list', { name: 'Incidents' })).getAllByRole('listitem');
    expect(read).toHaveTextContent(
      'Their unit’s records · from Patrol officer and Reserve (Dec 1, 2026 to Dec 15, 2026) · open to Patrol',
    );
    expect(write).toHaveTextContent('Not in effect. Incidents is switched off for this agency.');
    const [later] = within(screen.getByRole('list', { name: 'Cases' })).getAllByRole('listitem');
    expect(later).toHaveTextContent('Not yet in effect.');
    expect(later).toHaveTextContent('To come: the whole agency, from Supervisor');
    // How far it reaches is said once, there.
    expect(within(screen.getByRole('list', { name: 'Cases' })).queryByText('The whole agency')).toBeNull();
    // The server's note has the day as a computer writes it; the line below has it in words.
    expect(later).not.toHaveTextContent('2027-01-04');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says when the account is inactive, and what they may do over the whole jurisdiction', async () => {
    mock.permissions = ['admin.users', 'admin.roles'];
    mock.access.mockResolvedValue(
      accessOf({ isActive: false, units: [], scopesByUnit: false, jurisdictionPowers: ['jurisdiction.agency-setup'] }),
    );
    show();
    await open();
    expect(await screen.findByText('This account is inactive')).toBeInTheDocument();
    expect(screen.getByText('Set up the jurisdiction’s agencies')).toBeInTheDocument();
    expect(screen.getByText(/In no unit today\. This agency does not organize access by unit/)).toBeInTheDocument();
  });
});
