// The roles list (roadmap 1.3R PR 6) mounted with the API replaced: the standard roles, the agency's own and the retired ones
// apart, each opening its own screen and marked with how it stands to its default.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { AgencyRole } from './api';
import { role } from './roleTestData';

const mock = vi.hoisted(() => ({ roles: vi.fn<() => Promise<{ roles: AgencyRole[] }>>() }));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: ['admin.roles'], roles: ['Admin'] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params, className }: { children: ReactNode; to: string; params?: { role: string }; className?: string }) => (
    <a className={className} href={`/app${to.replace('$role', params?.role ?? '')}`}>
      {children}
    </a>
  ),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  allRolesQuery: { queryKey: ['admin', 'roles', 'all'], queryFn: () => mock.roles() },
}));

const { RolesScreen } = await import('./RolesScreen');

const show = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RolesScreen />
    </QueryClientProvider>,
  );
const pending = (permission: string) => ({
  permission,
  scope: 'agency',
  needs: [],
  canAccept: true,
  withoutHolding: false,
  refusal: null,
});
const row = (list: string, name: string) =>
  within(screen.getByRole('list', { name: list }))
    .getAllByRole('listitem')
    .find((li) => within(li).queryByRole('link', { name })) as HTMLElement;

describe('the roles list', () => {
  it('keeps the standard, the agency’s own and the retired roles apart, marks each, and passes axe', async () => {
    mock.roles.mockResolvedValue({
      roles: [
        role('Admin', { displayName: 'Administrator' }),
        role('Officer', { isCustomized: true, pending: [pending('a'), pending('b')] }),
        role('CustodianOfRecords', { displayName: 'Custodian of records', notice: 'Nobody in this agency holds the role.' }),
        role('Analyst', { isRetired: true }),
        role('custom-aaaaaaaaaaaa', { displayName: 'Reserve officer', kind: 'Custom', isCustomized: true, basedOn: 'Officer' }),
      ],
    });
    const { container } = show();
    const officer = (await screen.findByRole('link', { name: 'Officer' })).closest('li') as HTMLElement;
    expect(officer).toHaveTextContent('What Officer is for.');
    expect(officer).toHaveTextContent('Changed');
    expect(officer).toHaveTextContent('2 new in the default');
    expect(within(officer).getByRole('link')).toHaveAttribute('href', '/app/admin/roles/Officer');

    // A role that follows its default has no mark at all.
    const admin = row('Standard roles', 'Administrator');
    expect(admin).toHaveTextContent(/^AdministratorWhat Admin is for\.$/);

    // What an administrator should know about who holds a role stands beside it (roadmap 1.20 PR 7b).
    expect(row('Standard roles', 'Custodian of records')).toHaveTextContent('Nobody in this agency holds the role.');

    // A role of the agency's own never follows a default, so it is not "changed" from one.
    const reserve = row('Your agency’s own roles', 'Reserve officer');
    expect(reserve).toHaveTextContent('Custom');
    expect(reserve).not.toHaveTextContent('Changed');
    expect(row('Retired roles', 'Analyst')).toHaveTextContent('Retired');
    expect(within(screen.getByRole('list', { name: 'Standard roles' })).queryByRole('link', { name: 'Analyst' })).toBeNull();

    expect(screen.getByRole('link', { name: 'New role' })).toHaveAttribute('href', '/app/admin/roles/new');
    expect(screen.getByRole('link', { name: 'Settings by role' })).toHaveAttribute('href', '/app/admin/roles/settings');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says so where the agency has no role of its own and none retired', async () => {
    mock.roles.mockResolvedValue({ roles: [role('Admin')] });
    show();
    await screen.findByRole('link', { name: 'Admin' });
    expect(screen.getByText(/None yet\. A new role usually starts as a copy/)).toBeInTheDocument();
    expect(screen.getByText(/A role nobody needs can be retired/)).toBeInTheDocument();
  });

  it('shows a refused read as the server words it', async () => {
    mock.roles.mockRejectedValue(new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You lack admin.roles.' }));
    show();
    expect(await screen.findByRole('alert')).toHaveTextContent('You lack admin.roles.');
  });
});
