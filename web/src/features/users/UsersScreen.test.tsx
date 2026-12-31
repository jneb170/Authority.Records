// The Users screen (classic B1b) mounted with the API replaced: the list, its empty state and a refused read; Unlock and the
// resets only where they apply, never on the administrator's own row; the two confirmations in the classic page's words;
// a new user's temporary password shown once, copied, kept in no cache and gone after Done; the agencies limited to those
// the administrator may grant; and the server's refusals shown as they come, with what was typed kept.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { followAgencyChange, page as appPage, resetActiveAgencyForTests } from '../../auth/activeAgency';
import type { CurrentUser } from '../../auth/session';
import { expectSecretKeptNowhere, watchConsole } from '../../test/secretKeptNowhere';
import type { ManagedUser, UserOptions } from './api';

const ME = '0b5e4c1a-0000-4000-8000-000000000001';
const PASSWORD = 'Harbor-Lantern-Quiet-42';

const mock = vi.hoisted(() => ({
  list: vi.fn(),
  options: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  resetPassword: vi.fn(),
  unlock: vi.fn(),
  resetTwoStep: vi.fn(),
  remove: vi.fn(),
  templates: vi.fn(),
  removeTemplates: vi.fn(),
  navigate: vi.fn(),
  permissions: [] as string[],
  /** The agency the session works in: the dialog links to a person's page only for its people. */
  agencyId: undefined as string | undefined,
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () =>
    ({ userId: ME, agencyId: mock.agencyId, permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: React.ReactNode }) => <a href="/app/admin/personnel">{children}</a>,
  useNavigate: () => mock.navigate,
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: { timeZoneId: 'America/Chicago', hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' } },
    error: null,
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  usersQuery: (page: number, size: number) => ({
    queryKey: ['user-admin', 'list', page, size],
    queryFn: () => mock.list(page, size) as unknown,
  }),
  userOptionsQuery: { queryKey: ['user-admin', 'options'], queryFn: () => mock.options() as unknown },
  createUser: (...args: unknown[]) => mock.create(...args) as unknown,
  updateUser: (...args: unknown[]) => mock.update(...args) as unknown,
  resetPassword: (...args: unknown[]) => mock.resetPassword(...args) as unknown,
  unlockUser: (...args: unknown[]) => mock.unlock(...args) as unknown,
  resetTwoStep: (...args: unknown[]) => mock.resetTwoStep(...args) as unknown,
  deleteUser: (...args: unknown[]) => mock.remove(...args) as unknown,
  leftTemplatesQuery: (id: string) => ({
    queryKey: ['user-admin', 'templates', id],
    queryFn: () => mock.templates(id) as unknown,
  }),
  deleteLeftTemplates: (...args: unknown[]) => mock.removeTemplates(...args) as unknown,
}));

const { UsersScreen } = await import('./UsersScreen');
const { ReauthenticatePrompt } = await import('../../layout/ReauthenticatePrompt');

const options: UserOptions = {
  roles: [
    { name: 'Admin', displayName: 'Administrator' },
    { name: 'Officer', displayName: 'Officer' },
    { name: 'Records', displayName: 'Records clerk' },
  ],
  agencies: [
    { id: 'a1', name: 'Central Police', code: 'CEN', isActive: true, canGrant: true },
    { id: 'a2', name: 'North Police', code: 'NOR', isActive: true, canGrant: true },
    { id: 'a3', name: 'County Sheriff', code: 'CSO', isActive: true, canGrant: false },
  ],
  custodianNotice: null,
  agencyRoles: [],
};

const person = (id: string, first: string, last: string, over: Partial<ManagedUser> = {}): ManagedUser => ({
  id,
  email: `${first.toLowerCase()}@agency.example`,
  firstName: first,
  lastName: last,
  fullName: `${first} ${last}`,
  isActive: true,
  primaryAgencyId: 'a1',
  roles: ['Officer'],
  agencyIds: [],
  isLockedOut: false,
  mfaEnabled: false,
  ...over,
});

const me = person(ME, 'Avery', 'Admin', { roles: ['Admin'], mfaEnabled: true });
const dana = person('u-dana', 'Dana', 'Rivera', { isLockedOut: true, mfaEnabled: true, agencyIds: ['a2', 'a3'] });
const sam = person('u-sam', 'Sam', 'Ortiz', { isActive: false, roles: ['Officer', 'Records'] });
const users = [me, dana, sam];

const page = (items: ManagedUser[]) => ({
  items,
  totalCount: items.length,
  pageNumber: 1,
  pageSize: 50,
  totalPages: 1,
  firstItemNumber: items.length ? 1 : 0,
  lastItemNumber: items.length,
});

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <UsersScreen params={{ page: 1, size: 50 }} />
    </QueryClientProvider>,
  );
  return { ...view, client };
}

const refusal = (status: number, code: string, detail: string) =>
  new ApiProblem(status, { title: status === 403 ? 'Forbidden' : 'Refused', status, code, detail });

/** The temporary password is kept nowhere but in the screen's state, nor in a navigation the screen asked for. */
function expectPasswordKeptNowhere(client: QueryClient, consoleCalls: unknown[][]) {
  expectSecretKeptNowhere(PASSWORD, client, consoleCalls);
  expect(JSON.stringify(mock.navigate.mock.calls)).not.toContain(PASSWORD);
}

const row = async (name: string) =>
  (await screen.findByRole('rowheader', { name: new RegExp(name) })).closest('tr') as HTMLElement;

beforeEach(() => {
  mock.permissions = ['admin.users'];
  mock.agencyId = undefined;
  mock.list.mockReset().mockResolvedValue(page(users));
  mock.options.mockReset().mockResolvedValue(options);
  mock.create.mockReset().mockResolvedValue({ id: 'u-new', temporaryPassword: PASSWORD });
  mock.update.mockReset().mockResolvedValue(undefined);
  mock.resetPassword.mockReset().mockResolvedValue({ temporaryPassword: PASSWORD });
  mock.unlock.mockReset().mockResolvedValue(undefined);
  mock.resetTwoStep.mockReset().mockResolvedValue(undefined);
  mock.remove.mockReset().mockResolvedValue(undefined);
  mock.templates.mockReset().mockResolvedValue({ count: null });
  mock.removeTemplates.mockReset().mockResolvedValue(undefined);
  mock.navigate.mockReset();
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('the users screen', () => {
  it.each([
    [['admin.users'], 'A role for some days and one of your agency’s own are on'],
    [['admin.users', 'admin.roles'], 'A role for some days, one of your agency’s own, and what they may do are on'],
    [['admin.users', 'audit.read'], 'A role for some days, one of your agency’s own, and what they may do are on'],
  ])('points from the dialog to what the person’s page shows a holder of %j', async (permissions, sentence) => {
    mock.permissions = permissions;
    mock.agencyId = 'a1';
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Edit Sam Ortiz' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Sam Ortiz' });
    expect(dialog).toHaveTextContent(`${sentence} Sam Ortiz’s page.`);
  });

  it('lists the users the administrator manages, an inactive one dimmed, and passes axe', async () => {
    const { container } = show();
    const dana_ = await row('Dana Rivera');
    expect(within(dana_).getByText('dana@agency.example')).toBeInTheDocument();
    expect(within(dana_).getByText('Officer')).toBeInTheDocument();
    expect(within(dana_).getByText('Central Police')).toBeInTheDocument();
    const sam_ = await row('Sam Ortiz');
    expect(within(sam_).getByText('Officer, Records clerk')).toBeInTheDocument();
    expect(within(sam_).getByText('Inactive')).toBeInTheDocument();
    expect(within(dana_).queryByText('Inactive')).not.toBeInTheDocument();
    // Dimmed: its values muted and its name in italics.
    expect(within(sam_).getByText('Officer, Records clerk')).toHaveClass('inactive');
    expect(within(sam_).getByRole('button', { name: 'Edit Sam Ortiz' })).toHaveClass('inactiveName');
    expect(within(dana_).getByText('Officer')).not.toHaveClass('inactive');
    expect(within(await row('Avery Admin')).getByText('(you)')).toBeInTheDocument();
    expect(screen.getByText('3 users')).toBeInTheDocument();
    expect(mock.list).toHaveBeenCalledWith(1, 50);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says what stops while nobody is the custodian of records (roadmap 1.20 PR 7b)', async () => {
    const custodianNotice =
      'This agency holds records a court sealed, and nobody in it holds the Custodian of records role.';
    mock.options.mockResolvedValue({ ...options, custodianNotice });
    show();
    expect(await screen.findByText(custodianNotice)).toBeInTheDocument();
  });

  it('says so when there is no user to manage', async () => {
    mock.list.mockResolvedValue(page([]));
    show();
    expect(await screen.findByText('No users found in this jurisdiction.')).toBeInTheDocument();
  });

  it('shows a refused read as the server words it, not an empty list', async () => {
    mock.list.mockRejectedValue(refusal(403, 'forbidden', "You don't have permission to do this."));
    show();
    expect(await screen.findByText("You don't have permission to do this.")).toBeInTheDocument();
    expect(screen.queryByText('No users found in this jurisdiction.')).not.toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it("offers Unlock only for a locked user, the two-step Reset only for one with an app, and neither reset on one's own row", async () => {
    show();
    const dana_ = await row('Dana Rivera');
    expect(within(dana_).getByText('Locked')).toBeInTheDocument();
    expect(within(dana_).getByRole('button', { name: 'Unlock Dana Rivera' })).toBeInTheDocument();
    expect(within(dana_).getByRole('button', { name: 'Reset two-step sign-in of Dana Rivera' })).toBeInTheDocument();
    expect(within(dana_).getByRole('button', { name: 'Reset password of Dana Rivera' })).toBeInTheDocument();

    const sam_ = await row('Sam Ortiz');
    expect(within(sam_).queryByRole('button', { name: /Unlock/ })).not.toBeInTheDocument();
    expect(within(sam_).queryByRole('button', { name: /two-step/ })).not.toBeInTheDocument();
    expect(within(sam_).getByText('Not set up')).toBeInTheDocument();

    // The server refuses an administrator's own password and authenticator reset: the row links to their own pages.
    const mine = await row('Avery Admin');
    expect(within(mine).queryByRole('button', { name: /Reset/ })).not.toBeInTheDocument();
    expect(within(mine).getByRole('link', { name: 'Change your password' })).toHaveAttribute(
      'href',
      '/account/set-password',
    );
    expect(within(mine).getByRole('link', { name: 'Manage yours (two-step sign-in)' })).toHaveAttribute(
      'href',
      '/account/mfa',
    );
  });

  it('makes a user: the required fields first, then the password shown once, copied, in no cache, and gone after Done', async () => {
    const consoleCalls = watchConsole();
    const u = userEvent.setup();
    const { client } = show();
    await u.click(await screen.findByRole('button', { name: /New user/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New user' });
    expect(within(dialog).getByRole('textbox', { name: /^First name/ })).toHaveFocus();
    // An administrator never types a password (roadmap 1.5, D14): the form has no field for one.
    expect(dialog.querySelector('input[type=password]')).toBeNull();
    expect(
      within(dialog).getByText('A temporary password is made for the new user and shown once when you save.'),
    ).toBeInTheDocument();

    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Enter the first name.')).toBeInTheDocument();
    for (const message of [
      'Enter the last name.',
      'Enter the e-mail address.',
      'Choose the primary agency.',
      'At least one role is required.',
    ])
      expect(within(dialog).getByText(message)).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^First name/ })).toHaveFocus());
    expect(mock.create).not.toHaveBeenCalled();

    await u.type(within(dialog).getByRole('textbox', { name: /^First name/ }), ' Lee ');
    await u.type(within(dialog).getByRole('textbox', { name: /^Last name/ }), 'Park');
    await u.type(within(dialog).getByRole('textbox', { name: /^Email/ }), 'lee@agency.example');
    await u.click(within(dialog).getByRole('button', { name: /Primary agency/ }));
    // Only the agencies the administrator may grant.
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Central Police',
      'North Police',
    ]);
    await u.click(screen.getByRole('option', { name: 'North Police' }));
    expect(within(dialog).queryByRole('checkbox', { name: 'County Sheriff' })).not.toBeInTheDocument();
    await u.click(within(dialog).getByRole('checkbox', { name: 'Central Police' }));
    await u.click(within(dialog).getByRole('checkbox', { name: 'Officer' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));

    await waitFor(() =>
      expect(mock.create).toHaveBeenCalledWith({
        firstName: 'Lee',
        lastName: 'Park',
        email: 'lee@agency.example',
        primaryAgencyId: 'a2',
        roles: ['Officer'],
        agencyIds: ['a1'],
      }),
    );
    const shown = await screen.findByRole('region', { name: 'Temporary password for Lee Park' });
    expect(within(shown).getByLabelText('Temporary password')).toHaveTextContent(PASSWORD);
    expect(within(shown).getByText('The user must change it at first sign-in, within 7 days.')).toBeInTheDocument();
    expect(screen.getByText('User created successfully.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await u.click(within(shown).getByRole('button', { name: 'Copy' }));
    expect(await within(shown).findByText('Copied.')).toBeInTheDocument();
    expect(await navigator.clipboard.readText()).toBe(PASSWORD);

    // Held in the screen's state only.
    expectPasswordKeptNowhere(client, consoleCalls);

    await u.click(within(shown).getByRole('button', { name: 'Done' }));
    expect(screen.queryByText(PASSWORD)).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /Temporary password/ })).not.toBeInTheDocument();
  });

  it("names the user's agencies outside the administrator's and sends them back as they were", async () => {
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Edit Dana Rivera' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Dana Rivera' });
    expect(within(dialog).getByRole('checkbox', { name: 'North Police' })).toBeChecked();
    expect(within(dialog).getByText(/Also a member of County Sheriff/)).toBeInTheDocument();
    expect(within(dialog).getByRole('checkbox', { name: 'Active' })).toBeChecked();
    expect((await axe(dialog)).violations).toEqual([]);
    await u.click(within(dialog).getByRole('checkbox', { name: 'Active' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('u-dana', {
        firstName: 'Dana',
        lastName: 'Rivera',
        email: 'dana@agency.example',
        isActive: false,
        primaryAgencyId: 'a1',
        roles: ['Officer'],
        agencyIds: ['a2', 'a3'],
      }),
    );
    expect(await screen.findByText('User updated successfully.')).toBeInTheDocument();
  });

  it.each([
    ['an agency that is not theirs', 'forbidden', 'You can only manage users and agencies in your own agencies.'],
    [
      'a role they do not hold',
      'forbidden',
      "You can't give the Records role: it grants permissions you don't hold in North Police.",
    ],
    ['their own roles', 'forbidden', "You can't change your own roles."],
    [
      'an e-mail change of a user who holds more',
      'forbidden',
      "You can't change the e-mail address of a user whose roles grant more than you hold.",
    ],
    [
      "a demo account's e-mail address",
      'DemoAccount',
      "A demo account's e-mail address can't be changed while the demo is on.",
    ],
    // Roadmap 1.3 PR 7b-2, the owner's rulings of 13 December, about 14:29 (#705).
    [
      'a role taken away from a user who holds more',
      'forbidden',
      "This user's roles grant permissions you don't hold in their agencies, so you can't take a role away from them. " +
        'Ask an administrator who holds them.',
    ],
    [
      'a reactivation of a user who holds more',
      'forbidden',
      "This user's roles grant permissions you don't hold in their agencies, or hold only until a date, so you can't " +
        'reactivate their account. Ask an administrator who holds them.',
    ],
    ["a demo account's roles", 'DemoAccount', "A demo account's roles can't be changed while the demo is on."],
    // Roadmap 1.3 PR 7c: the separation of duties an agency enforces, and the owner's rulings of 13 December, about 16:09
    // (#706: Q3 a reactivation, Q4 a demo account's agencies).
    [
      'a grant of restricted access under Enforce',
      'separation-of-duties',
      'This agency enforces "User administration and restricted access", so you can\'t give restricted access you don\'t ' +
        'hold yourself: the Records role grants restricted.juvenile.',
    ],
    [
      'a reactivation under Enforce',
      'separation-of-duties',
      'This agency enforces "User administration and restricted access", so you can\'t reactivate a user whose role ' +
        "Records grants restricted access you don't hold (restricted.juvenile).",
    ],
    [
      'a conflict of duties under Enforce',
      'separation-of-duties',
      'An agency of this user enforces "User administration and restricted access", so they can\'t hold admin.roles, ' +
        'admin.users together with restricted.juvenile there.',
    ],
    ["a demo account's agencies", 'DemoAccount', "A demo account's agencies can't be changed while the demo is on."],
  ])('shows the refusal of %s as the server words it and keeps what was typed', async (_what, code, detail) => {
    mock.update.mockRejectedValue(refusal(403, code, detail));
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Edit Dana Rivera' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Dana Rivera' });
    const email = within(dialog).getByRole('textbox', { name: /^Email/ });
    await u.clear(email);
    await u.type(email, 'dana.r@agency.example');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText(detail)).toBeInTheDocument();
    expect(email).toHaveValue('dana.r@agency.example');
    expect(screen.getByRole('dialog', { name: 'Edit Dana Rivera' })).toBeInTheDocument();
  });

  it('saves the user once the administrator has given their password again, with the change as it was (roadmap 1.5 PR 7b)', async () => {
    // The screen's own request through the real client, to a server that wants the password first.
    const { updateUser } = await vi.importActual<typeof import('./api')>('./api');
    mock.update.mockImplementation((...args: Parameters<typeof updateUser>) => updateUser(...args));
    const sent: { path: string; body: unknown }[] = [];
    const json = (status: number, body: unknown) =>
      new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
        const path = new URL(request.url).pathname;
        if (path === '/api/v1/auth/antiforgery')
          return json(200, { headerName: 'RequestVerificationToken', requestToken: 't' });
        sent.push({ path, body: await request.json() });
        if (path === '/api/v1/auth/reauthenticate') return json(200, { state: 'active' });
        return sent.length === 1
          ? json(401, { status: 401, code: 'reauthentication-required', title: 'Password needed' })
          : new Response(null, { status: 204 });
      }),
    );
    try {
      const u = userEvent.setup();
      show();
      render(
        <ReauthenticatePrompt
          user={{ userId: ME, email: 'avery@agency.example' } as CurrentUser}
          page="/admin/users"
        />,
      );
      await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Edit Dana Rivera' }));
      const dialog = await screen.findByRole('dialog', { name: 'Edit Dana Rivera' });
      await u.click(within(dialog).getByRole('checkbox', { name: 'Active' }));
      await u.click(within(dialog).getByRole('button', { name: 'Save' }));

      const prompt = await screen.findByRole('dialog', { name: 'Confirm it’s you' });
      await u.type(within(prompt).getByLabelText(/Password/), 'the password{Enter}');
      expect(await screen.findByText('User updated successfully.')).toBeInTheDocument();
      expect(sent.map((r) => r.path)).toEqual([
        '/api/v1/users/u-dana',
        '/api/v1/auth/reauthenticate',
        '/api/v1/users/u-dana',
      ]);
      expect(sent[2]).toEqual(sent[0]);
      expect(sent[0]?.body).toMatchObject({ isActive: false });
      expect(mock.update).toHaveBeenCalledTimes(1);
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it("shows the last-administrator refusal as the server words it, on the dialog's Save and for a delete", async () => {
    // Roadmap 1.3 PR 7b: a role taken away, a deactivation or a deletion that would leave an agency with no administrator
    // is refused (409 last-administrator); the screen shows the server's words, as for any other refusal.
    const detail =
      'North Police would be left with no administrator (an active user of the agency, with a home agency, who holds ' +
      'admin.users and admin.roles there), so nothing was changed. Make another user an administrator there first.';
    mock.update.mockRejectedValue(refusal(409, 'last-administrator', detail));
    mock.remove.mockRejectedValue(refusal(409, 'last-administrator', detail));
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Edit Dana Rivera' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Dana Rivera' });
    const email = within(dialog).getByRole('textbox', { name: /^Email/ });
    await u.clear(email);
    await u.type(email, 'dana.r@agency.example');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText(detail)).toBeInTheDocument();
    expect(email).toHaveValue('dana.r@agency.example');

    await u.click(within(dialog).getByRole('button', { name: 'Delete user' }));
    await u.click(
      within(await screen.findByRole('alertdialog', { name: 'Delete User' })).getByRole('button', { name: 'Delete' }),
    );
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('u-dana'));
    expect(await screen.findByText(detail)).toBeInTheDocument();
    expect(screen.queryByText('User deleted.')).not.toBeInTheDocument();
  });

  it('puts an address already in use on the e-mail field', async () => {
    mock.create.mockRejectedValue(
      new ApiProblem(400, {
        code: 'validation',
        status: 400,
        errors: { Email: ["Username 'dana@agency.example' is already taken."] },
      }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /New user/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New user' });
    await u.type(within(dialog).getByRole('textbox', { name: /^First name/ }), 'Dee');
    await u.type(within(dialog).getByRole('textbox', { name: /^Last name/ }), 'Rivera');
    await u.type(within(dialog).getByRole('textbox', { name: /^Email/ }), 'dana@agency.example');
    await u.click(within(dialog).getByRole('button', { name: /Primary agency/ }));
    await u.click(await screen.findByRole('option', { name: 'Central Police' }));
    await u.click(within(dialog).getByRole('checkbox', { name: 'Officer' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText("Username 'dana@agency.example' is already taken.")).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^Email/ })).toHaveFocus());
    expect(within(dialog).getByRole('textbox', { name: /^Email/ })).toHaveAttribute('aria-invalid', 'true');
    expect(within(dialog).getByRole('textbox', { name: /^First name/ })).toHaveValue('Dee');
  });

  it("deletes from the user's dialog after asking, in the classic page's words", async () => {
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Sam Ortiz')).getByRole('button', { name: 'Edit Sam Ortiz' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Sam Ortiz' });
    await u.click(within(dialog).getByRole('button', { name: 'Delete user' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Delete User' });
    expect(ask).toHaveTextContent('Permanently delete user "Sam Ortiz"? This cannot be undone.');
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    expect(mock.remove).not.toHaveBeenCalled();
    expect(screen.getByRole('dialog', { name: 'Edit Sam Ortiz' })).toBeInTheDocument();

    await u.click(
      within(screen.getByRole('dialog', { name: 'Edit Sam Ortiz' })).getByRole('button', { name: 'Delete user' }),
    );
    await u.click(
      within(await screen.findByRole('alertdialog', { name: 'Delete User' })).getByRole('button', { name: 'Delete' }),
    );
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('u-sam'));
    expect(await screen.findByText('User deleted.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(mock.update).not.toHaveBeenCalled();
  });

  it('deletes, unread and after asking, the narrative templates somebody who has left kept for themselves', async () => {
    mock.templates.mockResolvedValue({ count: 3 });
    const u = userEvent.setup();
    const { container } = show();
    await u.click(await screen.findByRole('button', { name: 'Edit Sam Ortiz' }));
    const dialog = await screen.findByRole('dialog');
    expect(
      await within(dialog).findByText(/Sam Ortiz no longer writes reports and left 3 narrative templates/),
    ).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await u.click(within(dialog).getByRole('button', { name: 'Delete their templates' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Delete their narrative templates?' });
    expect(ask).toHaveTextContent('All 3 templates Sam Ortiz kept for themselves are deleted for good');
    expect(mock.removeTemplates).not.toHaveBeenCalled();
    await u.click(within(ask).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(mock.removeTemplates).toHaveBeenCalledWith('u-sam'));
    const said = await screen.findByText('Their narrative templates are deleted.');
    // The button is gone, so the focus goes to what replaced it, not to the page.
    await waitFor(() => expect(said).toHaveFocus());
    expect(screen.queryByRole('button', { name: 'Delete their templates' })).not.toBeInTheDocument();
    expect(mock.remove).not.toHaveBeenCalled();
  });

  it('shows a refused delete of their templates as the server words it, and offers it again', async () => {
    mock.templates.mockResolvedValue({ count: 1 });
    mock.removeTemplates.mockRejectedValue(refusal(403, 'forbidden', 'This user holds more than you do.'));
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Edit Sam Ortiz' }));
    await u.click(await screen.findByRole('button', { name: 'Delete their templates' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Delete their narrative templates?' });
    await u.click(within(ask).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('This user holds more than you do.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Delete their templates' })).toBeInTheDocument();
  });

  it("says nothing of templates for somebody who still writes, who left none, or on one's own row", async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Edit Dana Rivera' }));
    await waitFor(() => expect(mock.templates).toHaveBeenCalledWith('u-dana'));
    expect(screen.queryByRole('button', { name: 'Delete their templates' })).not.toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Cancel' }));
    mock.templates.mockClear().mockResolvedValue({ count: 0 });
    await u.click(await screen.findByRole('button', { name: 'Edit Sam Ortiz' }));
    await waitFor(() => expect(mock.templates).toHaveBeenCalledWith('u-sam'));
    expect(screen.queryByRole('button', { name: 'Delete their templates' })).not.toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Cancel' }));
    mock.templates.mockClear();
    await u.click(await screen.findByRole('button', { name: 'Edit Avery Admin' }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(mock.templates).not.toHaveBeenCalled();
  });

  it("shows the administrator's own roles and active state but does not offer to change them, nor to delete the account", async () => {
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Avery Admin')).getByRole('button', { name: 'Edit Avery Admin' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit Avery Admin' });
    expect(
      within(dialog).getByText("You can't change your own roles: another administrator changes them."),
    ).toBeInTheDocument();
    const officer = within(dialog).getByRole('checkbox', { name: 'Officer' });
    await u.click(officer);
    expect(officer).not.toBeChecked();
    expect(within(dialog).getByRole('checkbox', { name: 'Administrator' })).toBeChecked();
    // Nor to deactivate or delete their own account (the owner's ruling of 13 December, Q6), which the server refuses.
    expect(
      within(dialog).getByText("You can't deactivate or delete your own account: another administrator does that."),
    ).toBeInTheDocument();
    const active = within(dialog).getByRole('checkbox', { name: 'Active' });
    await u.click(active);
    expect(active).toBeChecked();
    expect(within(dialog).queryByRole('button', { name: 'Delete user' })).not.toBeInTheDocument();
    // Anyone else's roles are offered.
    await u.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await u.click(within(await row('Sam Ortiz')).getByRole('button', { name: 'Edit Sam Ortiz' }));
    const other = await screen.findByRole('dialog', { name: 'Edit Sam Ortiz' });
    expect(within(other).queryByText(/You can't change your own roles/)).not.toBeInTheDocument();
    await u.click(within(other).getByRole('checkbox', { name: 'Administrator' }));
    expect(within(other).getByRole('checkbox', { name: 'Administrator' })).toBeChecked();
    expect(within(other).getByRole('button', { name: 'Delete user' })).toBeInTheDocument();
  });

  it("asks before resetting two-step sign-in, in the classic page's words, and resets it", async () => {
    const u = userEvent.setup();
    show();
    await u.click(
      within(await row('Dana Rivera')).getByRole('button', { name: 'Reset two-step sign-in of Dana Rivera' }),
    );
    const ask = await screen.findByRole('alertdialog', { name: 'Reset two-step sign-in' });
    expect(ask).toHaveTextContent(
      'Turn off the authenticator app for "Dana Rivera"? Their old app and recovery codes stop working, they are signed out everywhere, and at their next sign-in they choose a new password and set up a new app. Confirm who is asking before you do this.',
    );
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    expect(mock.resetTwoStep).not.toHaveBeenCalled();

    await u.click(
      within(await row('Dana Rivera')).getByRole('button', { name: 'Reset two-step sign-in of Dana Rivera' }),
    );
    await u.click(
      within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Reset two-step sign-in' }),
    );
    await waitFor(() => expect(mock.resetTwoStep).toHaveBeenCalledWith('u-dana'));
    expect(
      await screen.findByText(
        'Two-step sign-in reset for Dana Rivera. They will set up a new authenticator app at their next sign-in.',
      ),
    ).toBeInTheDocument();
  });

  it('resets a password after asking, and shows the new one once, kept nowhere else', async () => {
    const consoleCalls = watchConsole();
    const u = userEvent.setup();
    const { client } = show();
    await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Reset password of Dana Rivera' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Reset password' });
    expect(ask).toHaveTextContent(
      'Replace the password of "Dana Rivera" with a temporary one? Their current password stops working, they are signed out everywhere, and they choose their own password when they sign in with the temporary one, within 7 days. Confirm who is asking before you do this.',
    );
    await u.click(within(ask).getByRole('button', { name: 'Reset password' }));
    await waitFor(() => expect(mock.resetPassword).toHaveBeenCalledWith('u-dana'));
    const shown = await screen.findByRole('region', { name: 'Temporary password for Dana Rivera' });
    expect(shown).toHaveTextContent(PASSWORD);
    expect(screen.getByText('Password reset for Dana Rivera.')).toBeInTheDocument();
    expectPasswordKeptNowhere(client, consoleCalls);
    await u.click(within(shown).getByRole('button', { name: 'Done' }));
    expect(screen.queryByText(PASSWORD)).not.toBeInTheDocument();
  });

  it.each([
    ['a new user', 'Jo Park'],
    ['a reset', 'Dana Rivera'],
  ])("keeps %s's temporary password on screen when another tab switches agency, until Done", async (kind, name) => {
    const load = vi.spyOn(appPage, 'load').mockImplementation(() => {});
    const u = userEvent.setup();
    const { client } = show();
    if (kind === 'a reset') {
      await u.click(within(await row(name)).getByRole('button', { name: `Reset password of ${name}` }));
      await u.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Reset password' }));
    } else {
      await row('Dana Rivera');
      await u.click(screen.getByRole('button', { name: /New user/ }));
      const dialog = await screen.findByRole('dialog', { name: 'New user' });
      await u.type(within(dialog).getByRole('textbox', { name: /^First name/ }), 'Jo');
      await u.type(within(dialog).getByRole('textbox', { name: /^Last name/ }), 'Park');
      await u.type(within(dialog).getByRole('textbox', { name: /^Email/ }), 'jo.park@example.test');
      await u.click(within(dialog).getByRole('button', { name: /Primary agency/ }));
      await u.click(await screen.findByRole('option', { name: 'North Police' }));
      await u.click(within(dialog).getByRole('checkbox', { name: 'Officer' }));
      await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    }
    const shown = await screen.findByRole('region', { name: `Temporary password for ${name}` });

    act(() => followAgencyChange(client, '11111111-1111-4111-8111-111111111111'));
    expect(load).not.toHaveBeenCalled();
    expect(shown).toHaveTextContent(PASSWORD);

    await u.click(within(shown).getByRole('button', { name: 'Done' }));
    expect(load).toHaveBeenCalledExactlyOnceWith(window.location.href);
    resetActiveAgencyForTests();
  });

  it('does not start afresh while a reset is still on its way', async () => {
    const load = vi.spyOn(appPage, 'load').mockImplementation(() => {});
    let answer: (value: { temporaryPassword: string }) => void = () => {};
    mock.resetPassword.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    const u = userEvent.setup();
    const { client } = show();
    await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Reset password of Dana Rivera' }));
    await u.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Reset password' }));

    act(() => followAgencyChange(client, '11111111-1111-4111-8111-111111111111'));
    expect(load).not.toHaveBeenCalled();

    act(() => answer({ temporaryPassword: PASSWORD }));
    expect(await screen.findByText(PASSWORD)).toBeInTheDocument();
    expect(load).not.toHaveBeenCalled();
    resetActiveAgencyForTests();
  });

  it('shows a refused reset as the server words it, and no password', async () => {
    const detail = "A demo account's password can't be reset while the demo is on.";
    mock.resetPassword.mockRejectedValue(refusal(403, 'DemoAccount', detail));
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Reset password of Dana Rivera' }));
    await u.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Reset password' }));
    expect(await screen.findByText(detail)).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /Temporary password/ })).not.toBeInTheDocument();
  });

  it('unlocks a locked user', async () => {
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Dana Rivera')).getByRole('button', { name: 'Unlock Dana Rivera' }));
    await waitFor(() => expect(mock.unlock).toHaveBeenCalledWith('u-dana'));
    expect(await screen.findByText('Dana Rivera is unlocked and can sign in again.')).toBeInTheDocument();
  });

  it('asks before discarding a change, and closes at once without one', async () => {
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Sam Ortiz')).getByRole('button', { name: 'Edit Sam Ortiz' }));
    let dialog = await screen.findByRole('dialog', { name: 'Edit Sam Ortiz' });
    await u.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await u.click(within(await row('Sam Ortiz')).getByRole('button', { name: 'Edit Sam Ortiz' }));
    dialog = await screen.findByRole('dialog', { name: 'Edit Sam Ortiz' });
    await u.type(within(dialog).getByRole('textbox', { name: /^Last name/ }), 'x');
    await u.keyboard('{Escape}');
    const ask = await screen.findByRole('alertdialog', { name: 'Discard your changes?' });
    await u.click(within(ask).getByRole('button', { name: 'Keep editing' }));
    expect(
      within(screen.getByRole('dialog', { name: 'Edit Sam Ortiz' })).getByRole('textbox', { name: /^Last name/ }),
    ).toHaveValue('Ortizx');
    await u.click(
      within(screen.getByRole('dialog', { name: 'Edit Sam Ortiz' })).getByRole('button', { name: 'Cancel' }),
    );
    await u.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Discard' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(mock.update).not.toHaveBeenCalled();
  });

  it('opens a new user with the New shortcut and saves it with the Save shortcut', async () => {
    const u = userEvent.setup();
    show();
    await row('Dana Rivera');
    await u.keyboard('{Alt>}n{/Alt}');
    const dialog = await screen.findByRole('dialog', { name: 'New user' });
    await u.type(within(dialog).getByRole('textbox', { name: /^First name/ }), 'Lee');
    await u.keyboard('{Alt>}s{/Alt}');
    // Sent only once the form is complete: the shortcut runs the same checks as Save.
    expect(await within(dialog).findByText('Enter the last name.')).toBeInTheDocument();
    expect(mock.create).not.toHaveBeenCalled();
  });

  it('offers nothing and reads nothing without admin.users', async () => {
    mock.permissions = ['records.read'];
    show();
    expect(await screen.findByText('Your role cannot manage users.')).toBeInTheDocument();
    expect(mock.list).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: /New user/ })).not.toBeInTheDocument();
  });
});
