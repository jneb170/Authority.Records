// Changing somebody's roles and saying whether they are agency personnel, on the person screen with the API replaced (roadmap 1.3R,
// PR 7): only the moves the server takes are offered, each says beforehand what signs the person out, each refusal stands where it
// belongs, and nobody has a choice where the server would refuse one.
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { resetUnsavedChangesForTests, unsavedChanges } from '../../components/useUnsavedGuard';
import type { CurrentUser } from '../../auth/session';
import type { Affiliation, AssignRoleRequest, PersonRoles, RoleAssignment, RoleToGive } from './api';

const ZOE = '22222222-2222-4222-8222-222222222222';
const ME = '99999999-9999-4999-8999-999999999999';

const mock = vi.hoisted(() => ({
  roles: vi.fn<(userId: string) => Promise<PersonRoles>>(),
  toGive: vi.fn<() => Promise<RoleToGive[]>>(),
  assign: vi.fn<(userId: string, body: AssignRoleRequest) => Promise<unknown>>(),
  end: vi.fn<(id: string, endsOn: string, version: number) => Promise<unknown>>(),
  revoke: vi.fn<(id: string, version: number) => Promise<unknown>>(),
  cancel: vi.fn<(id: string, version: number) => Promise<unknown>>(),
  mark: vi.fn<(userId: string, affiliation: Affiliation) => Promise<unknown>>(),
  settings: vi.fn<() => unknown>(),
  readSettings: vi.fn<() => Promise<never>>(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: ME, permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => mock.settings() }));
vi.mock('./api', async (original) => {
  const api = await original<typeof import('./api')>();
  return {
    ...api,
    personRolesQuery: (id: string, reader: 'manager' | 'reviewer') => ({
      ...api.personRolesQuery(id, reader),
      queryFn: () => mock.roles(id),
    }),
    rolesToGiveQuery: { ...api.rolesToGiveQuery, queryFn: () => mock.toGive() },
    assignRole: mock.assign,
    endRoleAssignment: mock.end,
    revokeRoleAssignment: mock.revoke,
    cancelRoleAssignment: mock.cancel,
    setAffiliation: mock.mark,
  };
});

const { PersonScreen } = await import('./PersonScreen');

const given = (id: string, displayName: string, over: Partial<RoleAssignment> = {}): RoleAssignment => ({
  id,
  role: displayName,
  displayName,
  isInactive: false,
  startsOn: '2026-12-01',
  endsOn: null,
  state: 'Current',
  assignedBy: 'Ada Admin',
  assignedAtUtc: '2026-12-01T15:00:00',
  changedBy: null,
  changedAtUtc: null,
  version: 4,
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
/** Zoe with these roles given for dates. */
const withRoles = (...assignments: RoleAssignment[]) => mock.roles.mockResolvedValue(rolesOf({ assignments }));

const refusal = (status: number, code: string, detail: string, more: object = {}) =>
  new ApiProblem(status, { status, code, detail, ...more });

let client: QueryClient;
function show(userId = ZOE) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <PersonScreen userId={userId} />
    </QueryClientProvider>,
  );
}

type User = ReturnType<typeof userEvent.setup>;
const openGive = async (u: User) => {
  await u.click(await screen.findByRole('button', { name: 'Give a role' }));
  return screen.findByRole('dialog', { name: 'Give Zoe Hart a role' });
};
const choose = async (u: User, dialog: HTMLElement, role: string) => {
  await u.click(await within(dialog).findByRole('button', { name: /Role/ }));
  await u.click(await screen.findByRole('option', { name: role }));
};
const enter = async (u: User, dialog: HTMLElement, label: RegExp, value: string) => {
  const field = within(dialog).getByLabelText(label);
  await u.clear(field);
  if (value) await u.type(field, value);
};
/** A role's own buttons, in the order they stand. */
const buttonsOf = async (displayName: string) => {
  const list = await screen.findByRole('list', { name: 'Roles of Zoe Hart' });
  const rows = within(list).getAllByRole('listitem');
  return rows
    .filter((li) => within(li).getByRole('heading').textContent === displayName)
    .flatMap((li) => within(li).queryAllByRole('button'));
};
const press = async (u: User, displayName: string, name: RegExp) => {
  const [button] = (await buttonsOf(displayName)).filter((b) => name.test(b.textContent));
  if (!button) throw new Error(`No ${name} on ${displayName}.`);
  await u.click(button);
};

const readable = { data: { timeZoneId: 'America/Chicago', assignmentEndingNoticeDays: 14 }, error: null };
/** The real query over a read that is refused: what `data`, `error` and `isFetched` do while it is asked again. */
const useRefusedSettings = () => useQuery({ queryKey: ['agency', 'settings'], queryFn: mock.readSettings });

beforeEach(() => {
  resetUnsavedChangesForTests();
  mock.settings.mockReset().mockReturnValue(readable);
  mock.readSettings.mockReset().mockRejectedValue(refusal(403, 'forbidden', 'Not yours to read.'));
  mock.permissions = ['admin.users'];
  mock.roles.mockReset().mockResolvedValue(rolesOf());
  mock.toGive.mockReset().mockResolvedValue([
    { name: 'Officer', displayName: 'Patrol officer' },
    { name: 'Supervisor', displayName: 'Supervisor' },
    { name: 'custom-1', displayName: 'Reserve officer' },
  ]);
  for (const call of [mock.assign, mock.end, mock.revoke, mock.cancel, mock.mark])
    call.mockReset().mockResolvedValue(undefined);
});

describe('giving a role', () => {
  it('sends it from today with its last day, says that it signs them out, and reads what changed again', async () => {
    const u = userEvent.setup();
    show();
    const dialog = await openGive(u);
    expect((await axe(dialog)).violations).toEqual([]);
    await u.click(await within(dialog).findByRole('button', { name: /Role/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Patrol officer',
      'Supervisor',
      'Reserve officer',
    ]);
    await u.click(screen.getByRole('option', { name: 'Supervisor' }));
    expect(within(dialog).getByLabelText(/^First day/)).toHaveValue('2026-12-09');
    expect(dialog).toHaveTextContent(
      'It counts at once. Zoe Hart is signed out and signs in again. With no last day, it stays until you set one or revoke it.',
    );
    await enter(u, dialog, /^Last day/, '2026-12-15');
    expect(dialog).toHaveTextContent('signs in again. It stops by itself after Dec 15, 2026.');

    const invalidate = vi.spyOn(client, 'invalidateQueries');
    withRoles(given('new', 'Supervisor', { startsOn: '2026-12-09', endsOn: '2026-12-15' }));
    await u.click(within(dialog).getByRole('button', { name: 'Give the role' }));
    expect(await screen.findByText('Zoe Hart has Supervisor from Dec 9, 2026 to Dec 15, 2026.')).toBeInTheDocument();
    expect(mock.assign.mock.calls).toEqual([
      [ZOE, { role: 'Supervisor', startsOn: '2026-12-09', endsOn: '2026-12-15', confirmRestrictedAccess: false }],
    ]);
    expect(await buttonsOf('Supervisor')).toHaveLength(3);
    expect(screen.queryByRole('dialog')).toBeNull();
    // The person and the list, what they may do where that is open, and who holds each role.
    expect(invalidate.mock.calls.map(([f]) => f?.queryKey)).toEqual([
      ['admin', 'personnel'],
      ['admin', 'person-access', ZOE],
      ['admin', 'role-holders'],
    ]);
  });

  it('from a later day signs nobody out, and leaves the last day out for good', async () => {
    const u = userEvent.setup();
    show();
    const dialog = await openGive(u);
    await choose(u, dialog, 'Reserve officer');
    await enter(u, dialog, /^First day/, '2027-01-04');
    expect(dialog).toHaveTextContent('It starts by itself on Jan 4, 2027, and signs nobody out.');
    expect(dialog).not.toHaveTextContent('signs in again');
    await u.click(within(dialog).getByRole('button', { name: 'Give the role' }));
    await screen.findByText('Zoe Hart has Reserve officer from Jan 4, 2027 with no last day.');
    expect(mock.assign).toHaveBeenCalledWith(ZOE, {
      role: 'custom-1',
      startsOn: '2027-01-04',
      endsOn: null,
      confirmRestrictedAccess: false,
    });
  });

  it('says when they hold the role for good already', async () => {
    const u = userEvent.setup();
    show();
    const dialog = await openGive(u);
    await choose(u, dialog, 'Supervisor');
    expect(dialog).not.toHaveTextContent('for good already');
    await choose(u, dialog, 'Patrol officer');
    expect(dialog).toHaveTextContent('They hold this role for good already.');
  });

  it('checks the role and the days before it sends anything, and says what to enter instead', async () => {
    const u = userEvent.setup();
    withRoles(given('now', 'Supervisor', { endsOn: '2026-12-15' }));
    show();
    const dialog = await openGive(u);
    const give = within(dialog).getByRole('button', { name: 'Give the role' });
    await waitFor(() => expect(give).toBeEnabled());
    await enter(u, dialog, /^First day/, '2026-12-08');
    await enter(u, dialog, /^Last day/, '2026-12-07');
    await u.click(give);
    expect(dialog).toHaveTextContent('Choose a role.');
    expect(dialog).toHaveTextContent('A role starts today, Dec 9, 2026, or later.');
    await choose(u, dialog, 'Supervisor');
    await enter(u, dialog, /^First day/, '2026-12-10');
    await u.click(give);
    expect(dialog).toHaveTextContent('The last day is the first day or a later one.');
    // They have the role on some of these days.
    await enter(u, dialog, /^Last day/, '2026-12-31');
    await u.click(give);
    expect(dialog).toHaveTextContent(
      'They have this role from Dec 1, 2026 to Dec 15, 2026: give it from Dec 16, 2026, or change that one first.',
    );
    expect(mock.assign).not.toHaveBeenCalled();
    await enter(u, dialog, /^First day/, '2026-12-16');
    await u.click(give);
    await waitFor(() => expect(mock.assign).toHaveBeenCalledTimes(1));
  });

  it.each([
    ['role-assignment.past-start', /^First day/],
    ['role-assignment.dates', /^Last day/],
    ['role-assignment.overlap', /Role/],
    ['role-retired', /Role/],
  ])('puts the refusal %s on its field, and reads the roles again', async (code, label) => {
    const u = userEvent.setup();
    mock.assign.mockRejectedValue(refusal(422, code, 'The server says so.'));
    show();
    const dialog = await openGive(u);
    await choose(u, dialog, 'Supervisor');
    const reads = mock.roles.mock.calls.length;
    await u.click(within(dialog).getByRole('button', { name: 'Give the role' }));
    await within(dialog).findByText('The server says so.');
    const field =
      code.endsWith('overlap') || code === 'role-retired'
        ? within(dialog).getByRole('button', { name: label })
        : within(dialog).getByLabelText(label);
    expect(field).toHaveAccessibleDescription(/The server says so\./);
    await waitFor(() => expect(field).toHaveFocus());
    await waitFor(() => expect(mock.roles.mock.calls.length).toBeGreaterThan(reads));
    // Not said twice, once on the field and once below.
    expect(within(dialog).getAllByText('The server says so.')).toHaveLength(1);
  });

  it('shows any other refusal as the server words it, and stays open', async () => {
    const u = userEvent.setup();
    mock.assign.mockRejectedValue(refusal(403, 'separation-of-duties', 'The two may not be held together.'));
    show();
    const dialog = await openGive(u);
    await choose(u, dialog, 'Supervisor');
    await u.click(within(dialog).getByRole('button', { name: 'Give the role' }));
    expect(await within(dialog).findByText('The two may not be held together.')).toBeInTheDocument();
    expect(within(dialog).getByText('Could not give the role')).toBeInTheDocument();
  });

  it('asks before it gives restricted access, naming who gets it, and gives nothing on a no', async () => {
    const u = userEvent.setup();
    mock.assign.mockImplementation((_, body) =>
      body.confirmRestrictedAccess
        ? Promise.resolve()
        : Promise.reject(
            refusal(422, 'confirmation-required', 'It opens restricted access.', {
              opens: [{ permission: 'restricted.sealed', area: 'Restricted', description: 'Read sealed records' }],
            }),
          ),
    );
    show();
    const dialog = await openGive(u);
    await choose(u, dialog, 'Reserve officer');
    const give = within(dialog).getByRole('button', { name: 'Give the role' });
    await u.click(give);
    let asked = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    // The role may hold what is limited to units they are not in.
    expect(asked).toHaveTextContent('As far as their units allow, Zoe Hart will be able to:');
    expect(asked).toHaveTextContent('Restricted: Read sealed records');
    await u.click(within(asked).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(mock.assign.mock.calls.map(([, b]) => b.confirmRestrictedAccess)).toEqual([false]);
    await u.click(give);
    asked = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    await u.click(within(asked).getByRole('button', { name: 'Give the access' }));
    await screen.findByText(/^Zoe Hart has Reserve officer/);
    expect(mock.assign.mock.calls.map(([, b]) => b.confirmRestrictedAccess)).toEqual([false, false, true]);
  });

  it('says of an inactive account that nobody uses it, not that somebody is signed out', async () => {
    const u = userEvent.setup();
    mock.roles.mockResolvedValue(rolesOf({ isActive: false }));
    show();
    const dialog = await openGive(u);
    expect(dialog).toHaveTextContent('It counts at once. Their account is inactive.');
    expect(dialog).not.toHaveTextContent('signed out');
  });
});

describe('what can be done to a role given for dates', () => {
  const words = async (name: string) => (await buttonsOf(name)).map((b) => b.childNodes[1]?.textContent?.trim());

  it('is what the server takes: by whether it has started, is on its first day, or can end no sooner', async () => {
    withRoles(
      given('running', 'Running'),
      given('dated', 'Dated', { endsOn: '2026-12-15' }),
      given('last', 'On its last day', { endsOn: '2026-12-09' }),
      given('first', 'On its first day', { startsOn: '2026-12-09' }),
      given('one', 'One day, today', { startsOn: '2026-12-09', endsOn: '2026-12-09' }),
      given('later', 'Later', { startsOn: '2027-01-04', state: 'Upcoming' }),
      given('later-one', 'One day, later', { startsOn: '2027-01-04', endsOn: '2027-01-04', state: 'Upcoming' }),
    );
    show();
    expect(await words('Running')).toEqual(['Set last day', 'Revoke now']);
    expect(await words('Dated')).toEqual(['End sooner', 'Revoke now']);
    expect(await words('On its last day')).toEqual(['Revoke now']);
    expect(await words('On its first day')).toEqual(['Set last day', 'Revoke now', 'Cancel']);
    expect(await words('One day, today')).toEqual(['Revoke now', 'Cancel']);
    expect(await words('Later')).toEqual(['Set last day', 'Cancel']);
    expect(await words('One day, later')).toEqual(['Cancel']);
    // A role held for good is changed on the Users screen.
    expect(await words('Patrol officer')).toEqual([]);
  });

  it('is nothing once it is over', async () => {
    const u = userEvent.setup();
    withRoles(given('gone', 'Auditor', { state: 'Revoked', endsOn: '2026-12-09' }));
    show();
    await u.click(await screen.findByText('1 role that is over'));
    const past = await screen.findByRole('list', { name: /1 role that is over/ });
    expect(within(past).queryAllByRole('button')).toEqual([]);
  });
});

describe('a nearer last day', () => {
  it('starts at the nearest one, is never later than it is, and signs nobody out', async () => {
    const u = userEvent.setup();
    withRoles(given('sup', 'Supervisor', { endsOn: '2026-12-15' }));
    show();
    await press(u, 'Supervisor', /^End sooner/);
    const dialog = await screen.findByRole('dialog', { name: 'Last day of Supervisor' });
    expect(dialog).toHaveAccessibleDescription(
      'Zoe Hart has it from Dec 1, 2026 to Dec 15, 2026. It stops at midnight after its last day, and signs nobody out. For longer, give the role again from Dec 16, 2026.',
    );
    const last = within(dialog).getByLabelText(/^Last day/);
    expect(last).toHaveValue('2026-12-09');
    expect(last).toHaveFocus();
    const save = within(dialog).getByRole('button', { name: 'Set the last day' });
    for (const [day, says] of [
      ['2026-12-08', 'The last day is today, Dec 9, 2026, or later. To stop the role at once, revoke it.'],
      ['2026-12-15', 'That is its last day already.'],
      ['2026-12-16', 'It already ends on Dec 15, 2026. For longer, give the role again from Dec 16, 2026.'],
      ['', 'Enter the last day.'],
    ] as const) {
      await enter(u, dialog, /^Last day/, day);
      await u.click(save);
      expect(last).toHaveAccessibleDescription(says);
    }
    expect(mock.end).not.toHaveBeenCalled();
    await enter(u, dialog, /^Last day/, '2026-12-11');
    expect((await axe(dialog)).violations).toEqual([]);
    withRoles(given('sup', 'Supervisor', { endsOn: '2026-12-11', version: 5 }));
    await u.click(save);
    expect(await screen.findByText('Supervisor ends on Dec 11, 2026, its last day.')).toBeInTheDocument();
    expect(mock.end.mock.calls).toEqual([['sup', '2026-12-11', 4]]);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Roles' })).toHaveFocus());
  });

  it('is the first day at the soonest while the role has yet to start', async () => {
    const u = userEvent.setup();
    withRoles(given('sup', 'Supervisor', { startsOn: '2027-01-04', state: 'Upcoming' }));
    show();
    await press(u, 'Supervisor', /^Set last day/);
    const dialog = await screen.findByRole('dialog', { name: 'Last day of Supervisor' });
    expect(within(dialog).getByLabelText(/^Last day/)).toHaveValue('2027-01-04');
    expect(dialog).toHaveTextContent('Zoe Hart has it from Jan 4, 2027 with no last day.');
    await enter(u, dialog, /^Last day/, '2027-01-03');
    await u.click(within(dialog).getByRole('button', { name: 'Set the last day' }));
    expect(dialog).toHaveTextContent('It starts on Jan 4, 2027: its last day is that day or a later one.');
    expect(mock.end).not.toHaveBeenCalled();
  });

  it('puts the server’s refusal of the day on the day', async () => {
    const u = userEvent.setup();
    withRoles(given('sup', 'Supervisor'));
    mock.end.mockRejectedValue(refusal(422, 'role-assignment.past-end', 'A role’s last day is today or later.'));
    show();
    await press(u, 'Supervisor', /^Set last day/);
    const dialog = await screen.findByRole('dialog', { name: 'Last day of Supervisor' });
    await u.click(within(dialog).getByRole('button', { name: 'Set the last day' }));
    await waitFor(() =>
      expect(within(dialog).getByLabelText(/^Last day/)).toHaveAccessibleDescription(
        'A role’s last day is today or later.',
      ),
    );
  });

  it('goes from what the role is now, once somebody else changed it', async () => {
    const u = userEvent.setup();
    withRoles(given('sup', 'Supervisor', { endsOn: '2026-12-31' }));
    mock.end.mockRejectedValueOnce(refusal(409, 'concurrency', 'Somebody changed it: read it again.'));
    show();
    await press(u, 'Supervisor', /^End sooner/);
    const dialog = await screen.findByRole('dialog', { name: 'Last day of Supervisor' });
    withRoles(given('sup', 'Supervisor', { endsOn: '2026-12-20', version: 9 }));
    await u.click(within(dialog).getByRole('button', { name: 'Set the last day' }));
    await within(dialog).findByText('Somebody changed it: read it again.');
    await waitFor(() => expect(dialog).toHaveTextContent('from Dec 1, 2026 to Dec 20, 2026'));
    await u.click(within(dialog).getByRole('button', { name: 'Set the last day' }));
    await screen.findByText('Supervisor ends on Dec 9, 2026, its last day.');
    expect(mock.end.mock.calls).toEqual([
      ['sup', '2026-12-09', 4],
      ['sup', '2026-12-09', 9],
    ]);
  });

  it('says the first day the agency would have no administrator', async () => {
    const u = userEvent.setup();
    withRoles(given('adm', 'Administrator'));
    mock.end.mockRejectedValue(
      refusal(409, 'last-administrator', 'Plano PD (from 2026-12-10) would be left.', { date: '2026-12-10' }),
    );
    show();
    await press(u, 'Administrator', /^Set last day/);
    const dialog = await screen.findByRole('dialog', { name: 'Last day of Administrator' });
    await u.click(within(dialog).getByRole('button', { name: 'Set the last day' }));
    expect(
      await within(dialog).findByText('The agency would have no administrator on Dec 10, 2026'),
    ).toBeInTheDocument();
    // As LastAdministratorRule counts them: every day without one, and no jurisdiction administrator.
    expect(dialog).toHaveTextContent(
      'Nothing was changed. First make somebody else an administrator for every day there would be none',
    );
    expect(dialog).toHaveTextContent('A jurisdiction administrator does not count.');
    expect(dialog).not.toHaveTextContent('2026-12-10');
  });
});

describe('revoking and cancelling', () => {
  const ask = (name: string) => screen.findByRole('alertdialog', { name });

  it('revokes at once after a question that says what it does, and puts the focus on the section', async () => {
    const u = userEvent.setup();
    withRoles(given('sup', 'Supervisor', { endsOn: '2026-12-15' }));
    show();
    await press(u, 'Supervisor', /^Revoke now/);
    const asked = await ask('Revoke Supervisor now?');
    expect(asked).toHaveTextContent('The role stops at once. Zoe Hart is signed out and signs in again.');
    expect(asked).toHaveTextContent('To let them finish the day, set today as its last day instead.');
    expect(asked).not.toHaveTextContent('for good');
    expect((await axe(asked)).violations).toEqual([]);
    withRoles(given('sup', 'Supervisor', { state: 'Revoked', endsOn: '2026-12-09' }));
    await u.click(within(asked).getByRole('button', { name: 'Revoke the role' }));
    expect(await screen.findByText('Supervisor is revoked: Zoe Hart no longer has it here.')).toBeInTheDocument();
    expect(mock.revoke.mock.calls).toEqual([['sup', 4]]);
    expect(screen.getByText('1 role that is over')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Roles' })).toHaveFocus());
  });

  it('says that the same role held for good stays', async () => {
    const u = userEvent.setup();
    withRoles(given('off', 'Patrol officer', { role: 'Officer' }));
    show();
    const list = await screen.findByRole('list', { name: 'Roles of Zoe Hart' });
    await u.click(within(list).getByRole('button', { name: /^Revoke now/ }));
    const asked = await ask('Revoke Patrol officer now?');
    expect(asked).toHaveTextContent('They also hold this role for good. That stays until it is taken away on Users.');
    await u.click(within(asked).getByRole('button', { name: 'Keep it' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(mock.revoke).not.toHaveBeenCalled();
    // Taken away here, the one held for good is still theirs: the notice must not say they have it no more.
    await u.click(within(list).getByRole('button', { name: /^Revoke now/ }));
    await u.click(within(await ask('Revoke Patrol officer now?')).getByRole('button', { name: 'Revoke the role' }));
    expect(
      await screen.findByText(
        'Patrol officer from Dec 1, 2026 with no last day is revoked. Zoe Hart still holds it for good.',
      ),
    ).toBeInTheDocument();
  });

  it('on the first day explains which of the two fits', async () => {
    const u = userEvent.setup();
    withRoles(given('sup', 'Supervisor', { startsOn: '2026-12-09' }));
    show();
    await press(u, 'Supervisor', /^Revoke now/);
    let asked = await ask('Revoke Supervisor now?');
    expect(asked).toHaveTextContent(
      'The history says they held it today. If it was given by mistake, cancel it instead.',
    );
    await u.click(within(asked).getByRole('button', { name: 'Keep it' }));
    await press(u, 'Supervisor', /^Cancel/);
    asked = await ask('Cancel Supervisor?');
    expect(asked).toHaveTextContent(
      'The role stops at once. Zoe Hart is signed out and signs in again. The history says it was called off. If they worked with it today, revoke it instead.',
    );
    await u.click(within(asked).getByRole('button', { name: 'Cancel the role' }));
    await screen.findByText('Supervisor from Dec 9, 2026 with no last day is cancelled.');
    expect(mock.cancel.mock.calls).toEqual([['sup', 4]]);
  });

  it('before the role starts says that nobody is signed out', async () => {
    const u = userEvent.setup();
    withRoles(given('sup', 'Supervisor', { startsOn: '2027-01-04', endsOn: '2027-01-08', state: 'Upcoming' }));
    show();
    await press(u, 'Supervisor', /^Cancel/);
    const asked = await ask('Cancel Supervisor?');
    expect(asked).toHaveTextContent(
      'It would start on Jan 4, 2027. Cancelled before then, it never counts, and nobody is signed out.',
    );
  });

  it('shows a refusal in the section, with the first day without an administrator, and reads the roles again', async () => {
    const u = userEvent.setup();
    withRoles(given('adm', 'Administrator'));
    mock.revoke.mockRejectedValueOnce(refusal(409, 'last-administrator', 'Nobody left.', { date: '2026-12-09' }));
    show();
    await press(u, 'Administrator', /^Revoke now/);
    const reads = mock.roles.mock.calls.length;
    await u.click(within(await ask('Revoke Administrator now?')).getByRole('button', { name: 'Revoke the role' }));
    expect(await screen.findByText('The agency would have no administrator on Dec 9, 2026')).toBeInTheDocument();
    await waitFor(() => expect(mock.roles.mock.calls.length).toBeGreaterThan(reads));
    mock.revoke.mockRejectedValueOnce(refusal(403, 'refused', 'You can’t end a role of theirs.'));
    await press(u, 'Administrator', /^Revoke now/);
    await u.click(within(await ask('Revoke Administrator now?')).getByRole('button', { name: 'Revoke the role' }));
    expect(await screen.findByText('You can’t end a role of theirs.')).toBeInTheDocument();
    expect(screen.queryByText('The agency would have no administrator on Dec 9, 2026')).toBeNull();
  });
});

describe('agency personnel', () => {
  const section = () => screen.findByRole('region', { name: 'Agency personnel' });
  const chosen = async () =>
    within(await section())
      .getAllByRole('radio')
      .filter((r) => (r as HTMLInputElement).checked)
      .map((r) => r.closest('label')?.textContent);

  it('is one choice of three, saved, and taken back', async () => {
    const u = userEvent.setup();
    const { container } = show();
    const box = await section();
    expect(within(box).getByRole('radiogroup')).toHaveAccessibleName('Is Zoe Hart agency personnel?');
    expect(await chosen()).toEqual(['Not said yet']);
    const save = within(box).getByRole('button', { name: 'Save' });
    expect(save).toBeDisabled();
    expect((await axe(container)).violations).toEqual([]);

    expect(unsavedChanges.any()).toBe(false);
    await u.click(within(box).getByRole('radio', { name: 'Not agency personnel' }));
    // Reported, so a switch of agency in another tab does not restart the page over it.
    expect(unsavedChanges.any()).toBe(true);
    mock.roles.mockResolvedValue(rolesOf({ affiliation: 'NonAgency' }));
    await u.click(save);
    expect(await screen.findByText('Zoe Hart is marked: not agency personnel.')).toBeInTheDocument();
    expect(unsavedChanges.any()).toBe(false);
    expect(await chosen()).toEqual(['Not agency personnel']);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Agency personnel' })).toHaveFocus());

    await u.click(within(box).getByRole('radio', { name: 'Not said yet' }));
    mock.roles.mockResolvedValue(rolesOf());
    await u.click(save);
    expect(await screen.findByText('What was said of Zoe Hart is taken back.')).toBeInTheDocument();
    expect(mock.mark.mock.calls).toEqual([
      [ZOE, 'NonAgency'],
      [ZOE, null],
    ]);
  });

  it('keeps the choice after a refusal, in the server’s words', async () => {
    const u = userEvent.setup();
    mock.mark.mockRejectedValue(refusal(422, 'refused', 'Other changes kept it waiting. Try again.'));
    show();
    const box = await section();
    await u.click(within(box).getByRole('radio', { name: 'Agency personnel' }));
    await u.click(within(box).getByRole('button', { name: 'Save' }));
    expect(await within(box).findByText('Other changes kept it waiting. Try again.')).toBeInTheDocument();
    expect(await chosen()).toEqual(['Agency personnel']);
    expect(within(box).getByRole('button', { name: 'Save' })).toBeEnabled();
  });
});

describe('who has no choice here', () => {
  const noChoice = async () => {
    expect(await screen.findByRole('list', { name: 'Roles of Zoe Hart' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Give a role' })).toBeNull();
    expect(await buttonsOf('Supervisor')).toEqual([]);
    expect(screen.queryByRole('radiogroup')).toBeNull();
    expect(mock.toGive).not.toHaveBeenCalled();
  };

  it('is whoever only reviews access', async () => {
    mock.permissions = ['audit.read'];
    withRoles(given('sup', 'Supervisor'));
    show();
    await noChoice();
    expect(screen.queryByText(/Nobody marks themselves/)).toBeNull();
  });

  it('is somebody on their own page, who is told who does it', async () => {
    mock.roles.mockResolvedValue(rolesOf({ userId: ME, assignments: [given('sup', 'Supervisor')] }));
    show(ME);
    await noChoice();
    expect(
      screen.getByText('Nobody marks themselves: another administrator does, or a jurisdiction administrator.'),
    ).toBeInTheDocument();
  });

  it('is anybody for a demo account while the demo is on', async () => {
    mock.roles.mockResolvedValue(rolesOf({ isProtectedDemoAccount: true, assignments: [given('sup', 'Supervisor')] }));
    show();
    await noChoice();
    expect(screen.getByText('A demo account is not marked while the demo is on.')).toBeInTheDocument();
  });

  it('is anybody for the marker of a jurisdiction administrator', async () => {
    mock.roles.mockResolvedValue(rolesOf({ hasHomeAgency: false }));
    show();
    expect(await screen.findByRole('region', { name: 'Agency personnel' })).toHaveTextContent(
      'Jurisdiction administrator',
    );
    expect(screen.queryByRole('radiogroup')).toBeNull();
  });
});

describe('a role that may not read the agency’s settings, while they are asked for again', () => {
  it('keeps the open dialog on the page', async () => {
    mock.settings.mockImplementation(useRefusedSettings);
    withRoles(given('a1', 'Supervisor'));
    const u = userEvent.setup();
    show();
    await press(u, 'Supervisor', /Revoke now/);
    await screen.findByRole('alertdialog');
    // As on coming back to the window; this second read never answers, so the page is looked at while it runs.
    mock.readSettings.mockReturnValue(new Promise<never>(() => {}));
    act(() => void client.refetchQueries({ queryKey: ['agency', 'settings'] }));
    await waitFor(() => expect(mock.readSettings).toHaveBeenCalledTimes(2));
    await act(() => new Promise((done) => setTimeout(done, 0)));
    expect(screen.getByRole('alertdialog')).toBeInTheDocument();
  });
});
