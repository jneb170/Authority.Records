// Settings by role (roadmap 3.11 PR 11) mounted with the API replaced: what everyone and each role has and why it may not be used,
// who may change the value for everyone, what is sent (the lock always), what a refusal says, and the order of the roles: moved by
// the buttons and by keyboard, saved as a whole, discarded, and put back to the standard one.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import { unsavedChanges } from '../../components/useUnsavedGuard';
import type { RoleSetting, RoleSettings } from './api';

const mock = vi.hoisted(() => ({
  read: vi.fn<() => Promise<RoleSettings>>(),
  set: vi.fn(),
  reset: vi.fn(),
  order: vi.fn(),
  standard: vi.fn(),
  permissions: [] as string[],
}));
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  roleSettingsQuery: { queryKey: ['admin', 'roles', 'settings'], queryFn: () => mock.read() },
  setValueByRole: (...args: unknown[]) => mock.set(...args) as unknown,
  resetValueByRole: (...args: unknown[]) => mock.reset(...args) as unknown,
  setRoleOrder: (...args: unknown[]) => mock.order(...args) as unknown,
  resetRoleOrder: () => mock.standard() as unknown,
}));

const { RoleSettingsScreen } = await import('./RoleSettingsScreen');
const { movedTo, orderShown } = await import('./RoleOrderSection');

const given = (role: string, over: Partial<RoleSetting> = {}): RoleSetting => ({
  role,
  ownValue: null,
  locked: false,
  value: 'Home',
  source: 'Default',
  lockedAbove: null,
  canOpen: true,
  ...over,
});

const order = [
  { role: 'Admin', name: 'Administrator', isRetired: false },
  { role: 'Records', name: 'Records clerk', isRetired: false },
  { role: 'Officer', name: 'Officer', isRetired: false },
  { role: 'custom:old', name: 'Old role', isRetired: true },
];

const answer = (
  roles: RoleSetting[] = order.map((r) => given(r.role)),
  over: Partial<RoleSettings['settings'][number]> = {},
  orderIsOwn = false,
): RoleSettings => ({
  order,
  orderIsOwn,
  settings: [
    {
      key: 'StartingScreen',
      title: 'Starting screen',
      description: 'Where a user starts.',
      choices: [
        { code: 'Home', label: 'Home' },
        { code: 'FirstList', label: 'First list' },
        { code: 'Search', label: 'Search' },
      ],
      agencyValue: 'Home',
      agencySource: 'Default',
      agencyOwnValue: null,
      agencyLocked: false,
      mayLock: true,
      roles,
      ...over,
    },
  ],
});

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RoleSettingsScreen />
    </QueryClientProvider>,
  );
}

const user = userEvent.setup();
const rows = async () =>
  within(await screen.findByRole('list', { name: 'Starting screen by role' })).getAllByRole('listitem');
const row = async (name: string) => {
  const found = (await rows()).find((r) => within(r).queryByRole('heading', { name }));
  if (!found) throw new Error(`no row for ${name}`);
  return found;
};
const press = (name: string | RegExp) => user.click(screen.getByRole('button', { name }));
const pick = async (option: string) => {
  await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: /Value/ }));
  await user.click(await screen.findByRole('option', { name: option }));
};
const names = () =>
  within(screen.getByRole('grid', { name: 'Roles, the highest first' }))
    .getAllByRole('row')
    .map((r) => /^\d(.+?)( \(retired\))?$/.exec(r.textContent ?? '')?.[1]);
const validation = (message: string) =>
  new ApiProblem(400, { status: 400, code: 'validation', title: 'Validation failed', errors: { Value: [message] } });

beforeEach(() => {
  mock.permissions = ['admin.roles', 'admin.config'];
  mock.read.mockReset().mockResolvedValue(answer());
  for (const f of [mock.set, mock.reset, mock.order, mock.standard]) f.mockReset().mockResolvedValue({});
});
// A dialog that closes gives the focus back some frames later, and could take it in the next test.
afterEach(async () => {
  await act(() => new Promise((done) => setTimeout(done, 50)));
});

describe('settings by role', () => {
  it('lists everyone, then the roles in their order, with what each has and why it may not be used', async () => {
    mock.read.mockResolvedValue(
      answer([
        given('Admin'),
        given('Records', { ownValue: 'Search', value: 'Search', source: 'Role', locked: true }),
        given('Officer', { ownValue: 'FirstList', canOpen: false }),
        given('custom:old', { ownValue: 'Search' }),
      ]),
    );
    const { container } = show();

    expect((await rows()).map((r) => within(r).getByRole('heading').textContent)).toEqual([
      'Everyone',
      'Administrator',
      'Records clerk',
      'Officer',
      'Old role',
    ]);
    expect(await row('Everyone')).toHaveTextContent('Home, the standard');
    expect(await row('Administrator')).toHaveTextContent('The same as everyone');
    expect(await row('Records clerk')).toHaveTextContent('SearchLocked: its people can’t choose their own');
    expect(await row('Officer')).toHaveTextContent(
      'This role’s permissions don’t open it, so its people don’t start there',
    );
    expect(await row('Old role')).toHaveTextContent('Retired: Search is kept for when it is reinstated.');
    expect(within(await row('Old role')).queryByRole('button')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('gives a role a value with its lock, and says so', async () => {
    show();
    await row('Records clerk');
    await press('Change for Records clerk');
    await pick('Search');
    await user.click(screen.getByRole('checkbox', { name: /can’t choose their own/ }));
    mock.read.mockResolvedValue(
      answer(order.map((r) => given(r.role, r.role === 'Records' ? { ownValue: 'Search', locked: true } : {}))),
    );
    await press('Save');

    expect(mock.set.mock.calls).toEqual([['Records', 'StartingScreen', 'Search', true]]);
    expect(await screen.findByText('Starting screen for Records clerk: Search, locked.')).toBeInTheDocument();
    expect(await row('Records clerk')).toHaveTextContent('Search');
  });

  it('says the lock is off where it is not chosen, and takes a value away', async () => {
    mock.read.mockResolvedValue(
      answer(order.map((r) => given(r.role, r.role === 'Records' ? { ownValue: 'Search', locked: true } : {}))),
    );
    show();
    await row('Records clerk');
    await press('Change for Records clerk');
    await user.click(await screen.findByRole('checkbox', { name: /can’t choose their own/ }));
    await press('Save');
    await waitFor(() => expect(mock.set.mock.calls).toEqual([['Records', 'StartingScreen', 'Search', false]]));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

    await press('Change for Records clerk');
    await pick('The same as everyone');
    await press('Save');
    await waitFor(() => expect(mock.reset.mock.calls).toEqual([['Records', 'StartingScreen']]));
    expect(
      await screen.findByText('Starting screen: Records clerk has the same as everyone again.'),
    ).toBeInTheDocument();
  });

  it('sends nothing when nothing changed, and keeps the dialog with the server’s words on a refusal', async () => {
    show();
    await row('Officer');
    await press('Change for Officer');
    await user.click(await screen.findByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(mock.set).not.toHaveBeenCalled();

    mock.set.mockRejectedValue(validation('Your agency has locked this for everyone.'));
    await press('Change for Officer');
    await pick('Search');
    await press('Save');
    expect(await screen.findByText('Your agency has locked this for everyone.')).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('changes the value for everyone with admin.config, and only shows it without', async () => {
    const { unmount } = show();
    await row('Everyone');
    await press('Change for everyone');
    await pick('Search');
    await user.click(screen.getByRole('checkbox', { name: /The same for everyone/ }));
    await press('Save');
    await waitFor(() => expect(mock.set.mock.calls).toEqual([[null, 'StartingScreen', 'Search', true]]));
    unmount();

    mock.permissions = ['admin.roles'];
    show();
    expect(within(await row('Everyone')).queryByRole('button')).toBeNull();
    expect(await row('Everyone')).toHaveTextContent('Set by somebody who may change the agency’s settings.');
    expect(within(await row('Officer')).getByRole('button')).toBeInTheDocument();
  });

  it('under a lock for everyone, offers only to take a role’s value away', async () => {
    mock.read.mockResolvedValue(
      answer(
        [given('Admin', { lockedAbove: 'Agency' }), given('Records', { ownValue: 'Search', lockedAbove: 'Agency' })],
        { agencyOwnValue: 'Home', agencyLocked: true },
      ),
    );
    show();
    expect(await row('Everyone')).toHaveTextContent('Locked: nobody who can open it may have another');
    expect(within(await row('Administrator')).queryByRole('button')).toBeNull();
    expect(await row('Records clerk')).toHaveTextContent('Not used while the value for everyone is locked.');

    await press('Take away the value of Records clerk');
    expect(mock.reset.mock.calls).toEqual([['Records', 'StartingScreen']]);
    expect(await screen.findByText('Starting screen: Records clerk has no value of its own now.')).toBeInTheDocument();
  });

  it('says where a role’s permissions don’t open what everyone has', async () => {
    mock.read.mockResolvedValue(
      answer([given('Admin', { value: 'Search', source: 'Agency' }), given('Officer', { value: 'Home' })], {
        agencyValue: 'Search',
        agencySource: 'Agency',
        agencyOwnValue: 'Search',
      }),
    );
    show();
    expect(await row('Administrator')).not.toHaveTextContent('permissions');
    expect(await row('Officer')).toHaveTextContent(
      'This role’s permissions don’t open Search, so its people don’t start there',
    );
  });

  it('folds many roles that have the same as everyone into one line, until they are asked for', async () => {
    const many = [
      ...order.slice(0, 3),
      ...['Supervisor', 'Investigator', 'Dispatcher', 'Analyst', 'Auditor'].map((role) => ({
        role,
        name: role,
        isRetired: false,
      })),
    ];
    mock.read.mockResolvedValue({
      ...answer(many.map((r) => given(r.role, r.role === 'Dispatcher' ? { ownValue: 'Search', value: 'Search' } : {}))),
      order: many,
    });
    const { container } = show();
    const names = async () => (await rows()).map((r) => within(r).queryByRole('heading')?.textContent ?? r.textContent);

    // What was set shows; the seven others are one line.
    expect(await names()).toEqual([
      'Everyone',
      'Dispatcher',
      '7 other roles have the same as everyone.Show all roles: Starting screen',
    ]);
    expect((await axe(container)).violations).toEqual([]);

    await press('Show all roles: Starting screen');
    expect((await names()).slice(0, -1)).toEqual(['Everyone', ...many.map((r) => r.name)]);
    expect(screen.getByRole('button', { name: 'Show only what was set: Starting screen' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
    // A role is given a value from the whole list.
    expect(screen.getByRole('button', { name: 'Change for Supervisor' })).toBeInTheDocument();
  });

  it('says so when the settings cannot be read', async () => {
    mock.read.mockRejectedValue(new ApiProblem(503, { status: 503, title: 'Unavailable' }));
    show();
    expect(await screen.findByText(/Could not load the settings by role/)).toBeInTheDocument();
  });
});

describe('the order of the roles', () => {
  it('moves a role by its buttons, keeps the keyboard with it at an end, and saves the whole order', async () => {
    show();
    await screen.findByRole('grid');
    expect(screen.getByRole('button', { name: 'Move Administrator up' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Save the order' })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Use the standard order' })).toBeNull();

    await press('Move Records clerk up');
    expect(names()).toEqual(['Records clerk', 'Administrator', 'Officer', 'Old role']);
    expect(screen.getByText('Records clerk is now 1 of 4.')).toBeInTheDocument();
    // The places are counted again, and which buttons work with them.
    expect(screen.getAllByRole('row').map((r) => r.textContent?.[0])).toEqual(['1', '2', '3', '4']);
    expect(screen.getByRole('button', { name: 'Move Records clerk up' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Move Administrator up' })).toBeEnabled();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Move Records clerk down' })).toHaveFocus());
    expect(unsavedChanges.any()).toBe(true);

    await press('Save the order');
    expect(mock.order.mock.calls).toEqual([[['Records', 'Admin', 'Officer', 'custom:old']]]);
    expect(await screen.findByText('The order of the roles is saved.')).toBeInTheDocument();
    expect(unsavedChanges.any()).toBe(false);
  });

  it('moves a role by keyboard on its handle', async () => {
    show();
    const grid = await screen.findByRole('grid');
    const handle = within(within(grid).getAllByRole('row')[2] as HTMLElement).getByRole('button', {
      name: /Drag Officer/,
    });
    act(() => handle.focus());
    await user.keyboard('{Enter}');
    await waitFor(() => expect(document.activeElement).toHaveAccessibleName(/Insert/));
    await user.keyboard('{ArrowUp}{ArrowUp}{Enter}');
    await waitFor(() => expect(names().indexOf('Officer')).not.toBe(2));
    expect(mock.order).not.toHaveBeenCalled();
  });

  it('discards what was moved', async () => {
    show();
    await screen.findByRole('grid');
    await press('Move Officer up');
    await press('Discard');
    expect(names()).toEqual(['Administrator', 'Records clerk', 'Officer', 'Old role']);
    expect(screen.getByRole('heading', { name: 'Order of the roles' })).toHaveFocus();
    expect(unsavedChanges.any()).toBe(false);
  });

  it('goes back to the standard order where the agency has its own', async () => {
    mock.read.mockResolvedValue(answer(undefined, {}, true));
    show();
    await screen.findByRole('grid');
    await press('Use the standard order');
    expect(mock.standard).toHaveBeenCalledTimes(1);
    expect(await screen.findByText('The roles are in their standard order again.')).toBeInTheDocument();
  });

  it('keeps what was moved and says the server’s reason when the order is refused', async () => {
    mock.order.mockRejectedValue(validation('That is more roles than an order can name.'));
    show();
    await screen.findByRole('grid');
    await press('Move Officer up');
    await press('Save the order');
    expect(await screen.findByText('That is more roles than an order can name.')).toBeInTheDocument();
    expect(names()).toEqual(['Administrator', 'Officer', 'Records clerk', 'Old role']);
  });

  it('puts a role made since last, and leaves out one that is gone', () => {
    expect(orderShown(order, ['gone', 'Officer', 'Admin']).map((r) => r.role)).toEqual([
      'Officer',
      'Admin',
      'Records',
      'custom:old',
    ]);
    expect(movedTo(['a', 'b', 'c'], 'a', 'c', 'after')).toEqual(['b', 'c', 'a']);
    expect(movedTo(['a', 'b', 'c'], 'c', 'a', 'before')).toEqual(['c', 'a', 'b']);
    expect(movedTo(['a', 'b'], 'a', 'a', 'after')).toEqual(['a', 'b']);
  });
});
