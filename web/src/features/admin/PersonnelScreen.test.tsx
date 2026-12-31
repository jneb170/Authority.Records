// The personnel list mounted with the API replaced: people with no primary unit today first, then by name; rows open the
// person screen; inactive accounts only when asked; no e-mail address and no role shown.
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { Personnel, ReviewPerson } from './api';

const mock = vi.hoisted(() => ({
  personnel: vi.fn<() => Promise<Personnel[]>>(),
  review: vi.fn<() => Promise<ReviewPerson[]>>(),
  noticeDays: 14,
  settingsError: undefined as unknown,
  /** Set to the real query over a read that is refused, for what happens while it is asked again. */
  useSettings: undefined as undefined | (() => unknown),
  readSettings: vi.fn<() => Promise<never>>(),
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
  reviewPeopleQuery: { queryKey: ['admin', 'personnel', 'review'], queryFn: () => mock.review() },
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () =>
    mock.useSettings
      ? mock.useSettings()
      : mock.settingsError
        ? { data: undefined, error: mock.settingsError, isFetched: true }
        : { data: { timeZoneId: 'America/Chicago', assignmentEndingNoticeDays: mock.noticeDays }, error: null },
}));
vi.mock('./dates', async (original) => ({
  ...(await original<typeof import('./dates')>()),
  todayIn: () => '2026-12-09',
}));

const { PersonnelScreen, personnelInOrder, personnelRows } = await import('./PersonnelScreen');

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

let client: QueryClient;
const useRefusedSettings = () => useQuery({ queryKey: ['agency', 'settings'], queryFn: mock.readSettings });

function show(includeInactive = false, onlyUnsaid = false) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <PersonnelScreen includeInactive={includeInactive} onlyUnsaid={onlyUnsaid} />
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
  mock.review.mockReset().mockResolvedValue([]);
  mock.noticeDays = 14;
  mock.settingsError = undefined;
  mock.useSettings = undefined;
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
    // Nor is this reader told who is agency personnel, or when a role ends: nothing says so, rather than "Not said yet".
    expect(container).not.toHaveTextContent('Not said yet');
    expect(screen.queryByRole('checkbox', { name: /agency personnel/ })).toBeNull();
    expect(mock.review).not.toHaveBeenCalled();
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
    const twins = personnelRows([person('b', 'Sam Lee', null), person('a', 'Sam Lee', null)], undefined, false);
    expect(personnelInOrder(twins, false).map((p) => p.userId)).toEqual(['a', 'b']);
    expect(personnelInOrder([...twins].reverse(), false).map((p) => p.userId)).toEqual(['a', 'b']);
  });

  const reviewed = (userId: string, displayName: string, over: Partial<ReviewPerson> = {}): ReviewPerson => ({
    userId,
    displayName,
    isActive: true,
    hasHomeAgency: true,
    affiliation: null,
    heldRoles: [],
    ...over,
  });

  it('tells whoever manages users who is agency personnel, who is left to mark, and what ends soon', async () => {
    mock.permissions = ['admin.org', 'admin.users', 'audit.read'];
    mock.personnel.mockResolvedValue([
      person('p1', 'Avery Cole', 'Patrol', { affiliation: 'Agency', hasHomeAgency: true, unitEndsOn: '2026-12-23' }),
      person('p2', 'Blake Dunn', 'Patrol', { affiliation: 'NonAgency', hasHomeAgency: true, roleEndsOn: '2026-12-10' }),
      person('p3', 'Casey Lin', 'Patrol', { affiliation: null, hasHomeAgency: true, unitEndsOn: '2026-12-24' }),
      person('p4', 'Dana Admin', 'Patrol', { affiliation: null, hasHomeAgency: false }),
    ]);
    const { container } = show();
    expect(await screen.findByRole('row', { name: /Avery Cole/ })).toHaveTextContent('Agency personnel');
    expect(screen.getByRole('row', { name: /Avery Cole/ })).toHaveTextContent(
      'A unit assignment ends in 14 days, on Dec 23, 2026',
    );
    expect(screen.getByRole('row', { name: /Blake Dunn/ })).toHaveTextContent('Not agency personnel');
    expect(screen.getByRole('row', { name: /Blake Dunn/ })).toHaveTextContent('A role ends tomorrow');
    expect(screen.getByRole('row', { name: /Casey Lin/ })).toHaveTextContent('Not said yet');
    // A day past the agency's notice is not marked.
    expect(screen.getByRole('row', { name: /Casey Lin/ })).not.toHaveTextContent('ends');
    // Nobody in the agency can mark a jurisdiction administrator, so they are not among those left.
    expect(screen.getByRole('row', { name: /Dana Admin/ })).toHaveTextContent('Jurisdiction administrator');
    expect(
      screen.getByRole('checkbox', { name: 'Only people not yet said to be agency personnel or not (1)' }),
    ).not.toBeChecked();
    // The structure's own list told all of it: the review's, a row of the log for each page, is not read.
    expect(mock.review).not.toHaveBeenCalled();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('marks no ending where the agency gives 0 days', async () => {
    mock.noticeDays = 0;
    mock.permissions = ['admin.org', 'admin.users'];
    mock.personnel.mockResolvedValue([
      person('p1', 'Avery Cole', 'Patrol', { unitEndsOn: '2026-12-09', roleEndsOn: '2026-12-09' }),
    ]);
    show();
    expect(await screen.findByRole('row', { name: /Avery Cole/ })).not.toHaveTextContent('ends');
    expect(screen.queryByRole('columnheader', { name: 'Ends soon' })).toBeNull();
  });

  it('keeps only those left to mark when asked, and keeps the other filter with it', async () => {
    const u = userEvent.setup();
    mock.permissions = ['admin.org', 'admin.users'];
    mock.personnel.mockResolvedValue([
      person('p1', 'Avery Cole', 'Patrol', { affiliation: 'Agency', hasHomeAgency: true }),
      person('p3', 'Casey Lin', 'Patrol', { affiliation: null, hasHomeAgency: true }),
      person('p4', 'Dana Admin', 'Patrol', { affiliation: null, hasHomeAgency: false }),
    ]);
    show(true, true);
    await screen.findByRole('row', { name: /Casey Lin/ });
    expect(rowNames()).toEqual(['Casey Lin']);
    await u.click(screen.getByRole('checkbox', { name: /^Only people not yet said/ }));
    expect(mock.navigate).toHaveBeenCalledWith({ to: '/admin/personnel', search: { inactive: true }, replace: true });
  });

  it('shows whoever reviews access the people from the review alone, with the roles they hold today', async () => {
    mock.permissions = ['audit.read'];
    mock.review.mockResolvedValue([
      reviewed('p1', 'Avery Cole', {
        affiliation: 'Agency',
        heldRoles: [
          { role: 'Officer', displayName: 'Patrol officer', startsOn: null, endsOn: null },
          { role: 'Supervisor', displayName: 'Supervisor', startsOn: '2026-12-01', endsOn: '2026-12-15' },
          { role: 'Auditor', displayName: 'Auditor', startsOn: '2026-12-20', endsOn: '2026-12-22' },
        ],
      }),
      reviewed('p2', 'Zoe Hart'),
    ]);
    show();
    const avery = await screen.findByRole('row', { name: /Avery Cole/ });
    expect(avery).toHaveTextContent('Patrol officer, Supervisor');
    expect(avery).not.toHaveTextContent('Auditor');
    expect(avery).toHaveTextContent('A role ends in 6 days, on Dec 15, 2026');
    expect(screen.getByRole('row', { name: /Zoe Hart/ })).toHaveTextContent('No role');
    // The units are the structure's, which this reader may not read: not asked for, and not shown as none.
    expect(mock.personnel).not.toHaveBeenCalled();
    expect(screen.queryByRole('columnheader', { name: /unit/i })).toBeNull();
    expect(document.body).not.toHaveTextContent('primary unit');
  });

  it('lists the people to a reviewer who may not read the agency’s settings, without what needs its day', async () => {
    mock.permissions = ['audit.read'];
    mock.settingsError = new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You need config.read.' });
    mock.review.mockResolvedValue([
      reviewed('p1', 'Avery Cole', {
        affiliation: 'Agency',
        heldRoles: [{ role: 'Auditor', displayName: 'Auditor', startsOn: '2026-12-20', endsOn: '2026-12-22' }],
      }),
      reviewed('p2', 'Zoe Hart'),
    ]);
    show();
    expect(await screen.findByRole('row', { name: /Avery Cole/ })).toHaveTextContent('Agency personnel');
    expect(rowNames()).toEqual(['Avery Cole', 'Zoe Hart']);
    // A role to come is not said to be held today, nor is anybody said to hold none.
    expect(screen.queryByRole('columnheader', { name: 'Roles today' })).toBeNull();
    expect(document.body).not.toHaveTextContent('No role');
    expect(
      screen.getByText(
        'The agency’s settings could not be read, so the roles held today and what ends soon are not shown. Open a person to see their roles.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByText('You need config.read.')).toBeNull();
  });

  it('keeps the rows while settings that could not be read are asked for again', async () => {
    mock.permissions = ['audit.read'];
    mock.useSettings = useRefusedSettings;
    mock.readSettings
      .mockReset()
      .mockRejectedValue(new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You need config.read.' }));
    mock.review.mockResolvedValue([reviewed('p1', 'Avery Cole')]);
    show();
    await screen.findByRole('row', { name: /Avery Cole/ });
    // As on coming back to the window; this second read never answers, so the list is looked at while it runs.
    mock.readSettings.mockReturnValue(new Promise<never>(() => {}));
    act(() => void client.refetchQueries({ queryKey: ['agency', 'settings'] }));
    await waitFor(() => expect(mock.readSettings).toHaveBeenCalledTimes(2));
    await act(() => new Promise((done) => setTimeout(done, 0)));
    expect(screen.getByRole('row', { name: /Avery Cole/ })).toBeInTheDocument();
  });

  it('takes the marker from the review for a reader of both lists whom the structure’s does not tell', async () => {
    mock.permissions = ['admin.org', 'audit.read'];
    mock.personnel.mockResolvedValue([person('p1', 'Avery Cole', 'Patrol'), person('p2', 'Zoe Hart', null)]);
    mock.review.mockResolvedValue([reviewed('p1', 'Avery Cole', { affiliation: 'NonAgency' })]);
    show();
    const avery = await screen.findByRole('row', { name: /Avery Cole/ });
    expect(avery).toHaveTextContent('Patrol');
    expect(avery).toHaveTextContent('Not agency personnel');
    // Somebody only one of the two reads has is not told as "not said yet", and not counted as left to mark.
    const zoe = screen.getByRole('row', { name: /Zoe Hart/ });
    expect(within(zoe).getAllByText('Not shown to you')).toHaveLength(2);
    expect(zoe).not.toHaveTextContent('No role');
    expect(screen.getByRole('checkbox', { name: /\(0\)$/ })).toBeInTheDocument();
  });

  it('passes over the filter for a reader who is not told the marker', async () => {
    show(false, true);
    await screen.findByRole('row', { name: /Ana Ruiz/ });
    expect(rowNames()).toHaveLength(4);
  });
});
