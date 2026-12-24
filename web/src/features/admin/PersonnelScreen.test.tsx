// The personnel list mounted with the API replaced: people with no primary unit today first, then by name; rows open the
// person screen; inactive accounts only when asked; no e-mail address and no role shown.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { Personnel } from './api';

const mock = vi.hoisted(() => ({
  personnel: vi.fn<() => Promise<Personnel[]>>(),
  navigate: vi.fn(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({ useNavigate: () => mock.navigate }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  personnelQuery: { queryKey: ['admin', 'personnel'], queryFn: () => mock.personnel() },
}));

const { PersonnelScreen, personnelInOrder } = await import('./PersonnelScreen');

const person = (
  userId: string,
  displayName: string,
  unit: string | null,
  over: Partial<Personnel> = {},
): Personnel => ({
  userId,
  displayName,
  email: `${userId}@example.test`,
  isActive: true,
  roles: ['RecordsClerk'],
  primaryUnitId: unit ? `unit-${unit}` : null,
  primaryUnitName: unit,
  unitEndsOn: null,
  roleEndsOn: null,
  ...over,
});

const people = [
  person('p1', 'Avery Cole', 'Patrol'),
  person('p2', 'Zoe Hart', null),
  person('p3', 'Blake Dunn', 'Investigations'),
  person('p4', 'Casey Lin', null, { isActive: false }),
  person('p5', 'Ana Ruiz', null),
];

function show(includeInactive = false) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <PersonnelScreen includeInactive={includeInactive} />
    </QueryClientProvider>,
  );
}

const rowNames = () =>
  screen
    .getAllByRole('row')
    .slice(1)
    .map((r) => within(r).getByRole('rowheader').textContent);

beforeEach(() => {
  mock.permissions = ['admin.org', 'config.read'];
  mock.personnel.mockReset().mockResolvedValue(people);
  mock.navigate.mockReset();
});

describe('the personnel list', () => {
  it('lists active people with no primary unit today first, then by name, each row opening the person, and passes axe', async () => {
    const { container } = show();
    await screen.findByRole('row', { name: /Ana Ruiz/ });
    expect(rowNames()).toEqual(['Ana Ruiz', 'Zoe Hart', 'Avery Cole', 'Blake Dunn']);
    const zoe = screen.getByRole('row', { name: /Zoe Hart/ });
    expect(zoe).toHaveTextContent('No primary unit');
    expect(zoe).toHaveAttribute('data-href', '/app/admin/personnel/p2');
    expect(screen.getByRole('row', { name: /Avery Cole/ })).toHaveTextContent('Patrol');
    expect(screen.getByRole('heading', { level: 1, name: 'Personnel' }).parentElement).toHaveTextContent(
      '4 people; 2 active people have no primary unit today',
    );
    // Managing the structure does not need an e-mail address or a role (PersonnelDto), even when the API sends them.
    expect(container).not.toHaveTextContent('@example.test');
    expect(container).not.toHaveTextContent('RecordsClerk');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('adds inactive accounts, marked, only when asked, and the box sets the search parameter', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('row', { name: /Ana Ruiz/ });
    expect(screen.queryByRole('row', { name: /Casey Lin/ })).not.toBeInTheDocument();
    await u.click(screen.getByRole('checkbox', { name: 'Include inactive accounts' }));
    expect(mock.navigate).toHaveBeenCalledWith({ to: '/admin/personnel', search: { inactive: true }, replace: true });
  });

  it('shows inactive accounts with the account column when the search asks for them', async () => {
    show(true);
    await screen.findByRole('row', { name: /Ana Ruiz/ });
    expect(rowNames()).toEqual(['Ana Ruiz', 'Casey Lin', 'Zoe Hart', 'Avery Cole', 'Blake Dunn']);
    expect(screen.getByRole('row', { name: /Casey Lin/ })).toHaveTextContent('Inactive');
    expect(screen.getByRole('checkbox', { name: 'Include inactive accounts' })).toBeChecked();
  });

  it('shows a refusal as the server words it', async () => {
    mock.personnel.mockRejectedValue(
      new ApiProblem(403, {
        title: 'Forbidden',
        status: 403,
        code: 'forbidden',
        detail: 'You do not have permission admin.org.',
      }),
    );
    show();
    expect(await screen.findByText('You do not have permission admin.org.')).toBeInTheDocument();
  });

  it('orders two people of one name by id, whatever order the server sends', () => {
    const twins = [person('b', 'Sam Lee', null), person('a', 'Sam Lee', null)];
    expect(personnelInOrder(twins, false).map((p) => p.userId)).toEqual(['a', 'b']);
    expect(personnelInOrder([...twins].reverse(), false).map((p) => p.userId)).toEqual(['a', 'b']);
  });
});
