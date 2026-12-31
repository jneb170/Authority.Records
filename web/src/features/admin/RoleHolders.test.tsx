// Who holds a role, and the role as whoever reviews access reads it (roadmap 1.3R, PR 7), mounted with the API replaced: a line for each
// person with every way they hold it, ten at first, another day only when asked, and nothing to change for a reader of the review.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { CurrentUser } from '../../auth/session';
import type { Reader, ReviewRole, RoleHolder } from './api';

const mock = vi.hoisted(() => ({
  holders: vi.fn<(role: string, on: string | null, reader: Reader) => RoleHolder[]>(),
  roles: [] as ReviewRole[],
  permissions: [] as string[],
  settingsRefused: false,
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    params,
  }: {
    children: ReactNode;
    to: string;
    params?: { userId?: string; role?: string };
  }) => (
    <a href={`/app${to.replace('$userId', params?.userId ?? '').replace('$role', params?.role ?? '')}`}>{children}</a>
  ),
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () =>
    mock.settingsRefused
      ? { data: undefined, error: null, isFetched: true }
      : { data: { timeZoneId: 'America/Chicago', assignmentEndingNoticeDays: 14 }, error: null },
}));
vi.mock('./dates', async (original) => ({
  ...(await original<typeof import('./dates')>()),
  todayIn: () => '2026-12-09',
}));
vi.mock('./api', async (original) => {
  const api = await original<typeof import('./api')>();
  return {
    ...api,
    reviewRolesQuery: { ...api.reviewRolesQuery, queryFn: () => mock.roles },
    roleHoldersQuery: (role: string, on: string | null, reader: Reader) => ({
      ...api.roleHoldersQuery(role, on, reader),
      queryFn: () => ({
        role,
        displayName: role,
        isRetired: false,
        on: on ?? '2026-12-09',
        holders: mock.holders(role, on, reader),
      }),
    }),
  };
});

const { RoleHolders } = await import('./RoleHolders');
const { RoleScreen } = await import('./RoleScreen');
const { RolesScreen } = await import('./RolesScreen');

const show = (ui: ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {ui}
    </QueryClientProvider>,
  );

const holder = (userId: string, displayName: string, over: Partial<RoleHolder> = {}): RoleHolder => ({
  userId,
  displayName,
  isActive: true,
  assignmentId: null,
  startsOn: null,
  endsOn: null,
  ...over,
});
const lines = async () => within(await screen.findByRole('list', { name: 'Who holds it' })).getAllByRole('listitem');

const auditor: ReviewRole = {
  role: 'Officer',
  displayName: 'Patrol officer',
  description: 'Writes reports.',
  kind: 'Default',
  basedOn: null,
  isCustomized: true,
  isRetired: false,
  grants: [
    {
      permission: 'incident.read',
      description: 'Read incidents',
      module: 'incidents',
      moduleName: 'Incidents',
      scope: 'agency',
    },
    {
      permission: 'incident.write',
      description: 'Write incidents',
      module: 'incidents',
      moduleName: 'Incidents',
      scope: 'own',
    },
    { permission: 'case.read', description: 'Read cases', module: 'cases', moduleName: 'Cases', scope: 'assigned' },
  ],
};

beforeEach(() => {
  mock.permissions = ['admin.roles', 'admin.users'];
  mock.holders.mockReset().mockReturnValue([]);
  mock.roles = [auditor];
  mock.settingsRefused = false;
});

describe('who holds a role', () => {
  it('is a line for each person, with every way they hold it, linked to their page, and passes axe', async () => {
    mock.holders.mockReturnValue([
      holder('a', 'Avery Cole'),
      holder('a', 'Avery Cole', { assignmentId: 'x', startsOn: '2026-12-01', endsOn: '2026-12-10' }),
      holder('b', 'Blake Dunn', { assignmentId: 'y', startsOn: '2026-12-01', isActive: false }),
    ]);
    const { container } = show(<RoleHolders roleKey="Officer" reader="manager" />);
    const [avery, blake, ...rest] = await lines();
    expect(rest).toEqual([]);
    expect(screen.getByText('2 people today')).toBeInTheDocument();
    expect(within(avery as HTMLElement).getByRole('link', { name: 'Avery Cole' })).toHaveAttribute(
      'href',
      '/app/admin/personnel/a',
    );
    expect(avery).toHaveTextContent('For good');
    expect(avery).toHaveTextContent('Dec 1, 2026 to Dec 10, 2026 ends tomorrow');
    expect(blake).toHaveTextContent('inactive account');
    expect(blake).toHaveTextContent('From Dec 1, 2026');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('names people without a link to a reader who can open nobody’s page', async () => {
    mock.permissions = ['admin.roles'];
    mock.holders.mockReturnValue([holder('a', 'Avery Cole')]);
    show(<RoleHolders roleKey="Officer" reader="manager" />);
    expect((await lines())[0]).toHaveTextContent('Avery Cole');
    expect(screen.queryByRole('link')).toBeNull();
  });

  it('shows ten people until all are asked for, and says when there is nobody', async () => {
    const u = userEvent.setup();
    mock.holders.mockReturnValue(Array.from({ length: 12 }, (_, i) => holder(`p${i}`, `Person ${i}`)));
    const { unmount } = show(<RoleHolders roleKey="Officer" reader="manager" />);
    expect(await lines()).toHaveLength(10);
    await u.click(screen.getByRole('button', { name: 'Show all 12' }));
    expect(await lines()).toHaveLength(12);
    unmount();
    mock.holders.mockReturnValue([]);
    show(<RoleHolders roleKey="Auditor" reader="manager" />);
    expect(await screen.findByText('Nobody today')).toBeInTheDocument();
  });

  it('asks for a later day only once it is a day and the button is pressed', async () => {
    const u = userEvent.setup();
    mock.holders.mockImplementation((_, on) =>
      on ? [holder('b', 'Blake Dunn', { assignmentId: 'y', startsOn: '2027-01-04', endsOn: '2027-01-08' })] : [],
    );
    show(<RoleHolders roleKey="Officer" reader="manager" />);
    await screen.findByText('Nobody today');
    await u.click(screen.getByText('On a later day'));
    const ask = screen.getByRole('button', { name: 'Show who holds it then' });
    await u.click(ask);
    expect(screen.getByText('Enter a day.')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2026-12-08' } });
    await u.click(ask);
    expect(screen.getByText(/^Enter today or a later day\./)).toBeInTheDocument();
    expect(mock.holders).toHaveBeenCalledTimes(1);
    fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2027-01-05' } });
    await u.click(ask);
    expect(await screen.findByText('1 person on Jan 5, 2027')).toBeInTheDocument();
    // Near the day asked about is not near today.
    expect((await lines())[0]).not.toHaveTextContent('ends');
    expect(mock.holders).toHaveBeenLastCalledWith('Officer', '2027-01-05', 'manager');
    await u.click(screen.getByRole('button', { name: 'Back to today' }));
    expect(await screen.findByText('Nobody today')).toBeInTheDocument();
  });
});

describe('who holds a role, to a reader whose role may not read the agency’s settings (config.read)', () => {
  it('says that the endings are not marked, and still takes a later day from the today the server answered', async () => {
    mock.settingsRefused = true;
    const u = userEvent.setup();
    mock.holders.mockReturnValue([
      holder('a', 'Avery Cole', { assignmentId: 'x', startsOn: '2026-12-01', endsOn: '2026-12-10' }),
    ]);
    show(<RoleHolders roleKey="Officer" reader="reviewer" />);
    expect((await lines())[0]).not.toHaveTextContent('ends');
    const line = 'The agency’s settings could not be read, so which of these end soon is not shown.';
    expect(screen.getByText(line)).toBeInTheDocument();
    await u.click(screen.getByText('On a later day'));
    const ask = screen.getByRole('button', { name: 'Show who holds it then' });
    fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2026-12-08' } });
    await u.click(ask);
    expect(screen.getByText(/^Enter today or a later day\./)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2027-01-05' } });
    await u.click(ask);
    expect(await screen.findByText('1 person on Jan 5, 2027')).toBeInTheDocument();
    expect(screen.queryByText(line)).toBeNull();
    // Still offered for another day, and judged by the same today.
    expect(screen.getByRole('button', { name: 'Show who holds it then' })).toBeInTheDocument();
  });
});

describe('the roles for whoever reviews access', () => {
  beforeEach(() => {
    mock.permissions = ['audit.read'];
  });

  it('are listed from the review, with no way to make or change one', async () => {
    show(<RolesScreen />);
    expect(await screen.findByRole('link', { name: 'Patrol officer' })).toHaveAttribute(
      'href',
      '/app/admin/roles/Officer',
    );
    expect(screen.getByText('Changed')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /New role|Settings by role/ })).toBeNull();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('open to what the role holds, in words, and who holds it, with nothing to change, and pass axe', async () => {
    const u = userEvent.setup();
    mock.holders.mockReturnValue([holder('a', 'Avery Cole')]);
    const { container } = show(<RoleScreen roleKey="Officer" />);
    expect(await screen.findByRole('heading', { level: 1, name: 'Patrol officer' })).toBeInTheDocument();
    expect(await lines()).toHaveLength(1);
    expect(mock.holders).toHaveBeenCalledWith('Officer', null, 'reviewer');
    await u.click(await screen.findByRole('button', { name: 'Open all' }));
    const incidents = await screen.findByRole('list', { name: 'Incidents' });
    expect(
      within(incidents)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['Read incidentsThe whole agency', 'Write incidentsTheir own records']);
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(screen.queryByRole('button', { name: /Save|Retire|Name and description|Reset/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('are a page that does not exist for a key the agency does not have', async () => {
    show(<RoleScreen roleKey="custom-none" />);
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  });
});
