// The home page with the session, the settings and its reads replaced: what each role is shown, and that a record type
// the user cannot read is not shown at all, nor asked for.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

let permissions: string[] = [];
const asked: string[] = [];
let awaiting: unknown[] = [];
let returned: unknown[] = [];
let failAwaiting = false;
let caseCounts: Record<string, number> = {};
let taskRows: unknown[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    params,
    search,
    className,
  }: {
    children: ReactNode;
    to: string;
    params?: Record<string, string>;
    search?: object;
    className?: string;
  }) => (
    <a
      className={className}
      href={`/app${to.replace(/\$(\w+)/g, (_, k: string) => params?.[k] ?? '')}${search && Object.keys(search).length ? `?${new URLSearchParams(search as Record<string, string>)}` : ''}`}
    >
      {children}
    </a>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', displayName: 'Demo Visitor 4041', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
const page = (items: unknown[]) => ({ items, totalCount: items.length, pageNumber: 1, pageSize: 10 });
vi.mock('./api', async (original) => {
  const actual = await original<typeof import('./api')>();
  return {
    ...actual,
    awaitingReviewQuery: {
      ...actual.awaitingReviewQuery,
      queryFn: () => {
        asked.push('awaiting');
        return failAwaiting ? Promise.reject(new Error('down')) : Promise.resolve(page(awaiting));
      },
    },
    returnedToMeQuery: {
      ...actual.returnedToMeQuery,
      queryFn: () => {
        asked.push('returned');
        return Promise.resolve(page(returned));
      },
    },
  };
});

vi.mock('../cases/api', async (original) => {
  const actual = await original<typeof import('../cases/api')>();
  return {
    ...actual,
    caseCountsQuery: {
      ...actual.caseCountsQuery,
      queryFn: () => {
        asked.push('case-counts');
        return Promise.resolve(counts(caseCounts));
      },
    },
    myTasksQuery: {
      ...actual.myTasksQuery,
      queryFn: () => {
        asked.push('my-tasks');
        return Promise.resolve(taskRows);
      },
    },
  };
});

const { counts } = await import('../cases/fixtures');
const { HomeScreen } = await import('./HomeScreen');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <HomeScreen />
    </QueryClientProvider>,
  );
}

const report = (n: number, extra: object = {}) => ({
  reviewId: `r${n}`,
  incidentId: `i${n}`,
  recordNumber: 10000 + n,
  incidentNum: `26-00000${n}`,
  description: 'Theft',
  submittedByName: 'D. Reyes',
  submittedAtUtc: '2026-11-27T15:00:00Z',
  nibrsErrorCount: 0,
  ...extra,
});

const everything = [
  'records.read',
  'incident.read',
  'incident.write',
  'incident.approve',
  'arrest.read',
  'arrest.write',
  'citation.read',
  'citation.write',
  'name.read',
  'name.write',
];

beforeEach(() => {
  permissions = [...everything];
  asked.length = 0;
  awaiting = [];
  returned = [];
  failAwaiting = false;
  caseCounts = {};
  taskRows = [];
});

describe('the home page', () => {
  it('welcomes the user, offers a tile for each area and the queues, reads no record list, and passes axe', async () => {
    awaiting = [report(1)];
    const { container } = mount();
    expect(screen.getByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(screen.getByText('Demo Visitor 4041')).toBeInTheDocument();
    for (const area of ['Incidents', 'Arrests', 'Citations', 'Names'])
      expect(screen.getByRole('heading', { level: 3, name: area })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'New citation' })).toHaveAttribute('href', '/app/citations/new');
    expect(screen.getByRole('link', { name: 'New arrest' })).toHaveAttribute('href', '/app/arrests/new');
    expect(await screen.findByRole('heading', { name: 'Reports needing you' })).toBeInTheDocument();
    // Only the queues are read: no record list, whose read is audited as naming the records on its page.
    expect([...new Set(asked)].sort()).toEqual(['awaiting', 'returned']);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows no tile, count or queue for a record type the user cannot read, and asks for none', async () => {
    permissions = ['records.read', 'name.read'];
    mount();
    expect(screen.getByRole('heading', { level: 3, name: 'Names' })).toBeInTheDocument();
    for (const area of ['Incidents', 'Arrests', 'Citations'])
      expect(screen.queryByRole('heading', { level: 3, name: area })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Reports needing you' })).toBeNull();
    // Without write, no New.
    expect(screen.queryByRole('link', { name: 'New name' })).toBeNull();
    await new Promise((r) => setTimeout(r, 0));
    expect(asked).toEqual([]);
  });

  it('offers New only where the user may write', () => {
    permissions = ['records.read', 'incident.read', 'arrest.read', 'arrest.write'];
    mount();
    expect(screen.queryByRole('link', { name: 'New incident' })).toBeNull();
    expect(screen.getByRole('link', { name: 'New arrest' })).toBeInTheDocument();
  });

  it('lists the reports awaiting review and those returned, each only for a role its route admits', async () => {
    awaiting = [report(1), report(2, { nibrsErrorCount: 2 })];
    returned = [
      report(3, {
        returnComments: 'Add the victim',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      }),
    ];
    mount();
    const awaitingTable = await screen.findByRole('grid', { name: 'Reports awaiting my review' });
    expect(within(awaitingTable).getByText('26-000001')).toBeInTheDocument();
    expect(within(awaitingTable).getByText('2 errors')).toBeInTheDocument();
    const returnedTable = screen.getByRole('grid', { name: 'Reports returned to me' });
    expect(within(returnedTable).getByText('Add the victim')).toBeInTheDocument();
    expect(within(returnedTable).getByText('Sgt. Ortiz')).toBeInTheDocument();

    // In the agency's zone: 15:00 UTC is 09:00 in Chicago.
    expect(within(awaitingTable).getAllByText(/09:00/).length).toBeGreaterThan(0);
  });

  it('does not ask an author who may not approve for the reports awaiting review', async () => {
    returned = [
      report(3, {
        returnComments: 'Add the victim',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      }),
    ];
    permissions = ['records.read', 'incident.read', 'incident.write'];
    mount();
    await screen.findByRole('grid', { name: 'Reports returned to me' });
    expect(asked).toEqual(['returned']);
  });

  it('does not ask a reviewer who may not write for the reports returned to them', async () => {
    awaiting = [report(1)];
    permissions = ['records.read', 'incident.read', 'incident.approve'];
    mount();
    await screen.findByRole('grid', { name: 'Reports awaiting my review' });
    expect(asked).toEqual(['awaiting']);
  });

  it('shows no review section when both queues are empty, and says so when one could not be read', async () => {
    mount();
    await new Promise((r) => setTimeout(r, 0));
    expect(asked.sort()).toEqual(['awaiting', 'returned']);
    expect(screen.queryByRole('heading', { name: 'Reports needing you' })).toBeNull();
    failAwaiting = true;
    mount();
    expect(await screen.findByText(/Could not load the review queues/)).toBeInTheDocument();
  });

  it('drops the classic home sections: no counts, activity or map placeholder, and no link to the classic home', () => {
    mount();
    for (const title of ['Current records', 'Recent activity', 'Activity map'])
      expect(screen.queryByRole('heading', { name: title })).toBeNull();
    expect(screen.queryByRole('link', { name: /classic home page/ })).toBeNull();
  });

  describe('work waiting', () => {
    const withCases = [...everything, 'case.read', 'case.supervise'];

    it('shows each non-zero count as a link to its list, hides zeros, and lists the next tasks', async () => {
      permissions = withCases;
      caseCounts = { mine: 3, myTasks: 2, myOverdueTasks: 1, toScreen: 4, unassigned: 0, awaitingApproval: 0 };
      taskRows = [
        {
          task: { id: 't1', caseId: 'c1', typeLabel: 'Interview witness', dueOn: '2026-11-20', isOverdue: true },
          incidentRecordNumber: 41,
          incidentNum: '26-004101',
        },
      ];
      mount();
      const block = (await screen.findByRole('heading', { level: 2, name: 'Work waiting' })).closest('section');
      if (!block) throw new Error('No work-waiting section');
      const link = (name: RegExp) => within(block).getByRole('link', { name });
      expect(link(/My cases/)).toHaveAttribute('href', '/app/cases?queue=mine');
      expect(link(/My open tasks/)).toHaveAttribute('href', '/app/cases?queue=tasks');
      expect(link(/My overdue tasks/)).toHaveAttribute('href', '/app/cases?queue=tasks');
      expect(link(/To screen/)).toHaveAttribute('href', '/app/cases?queue=screening');
      expect(within(link(/My cases/)).getByText('3')).toBeInTheDocument();
      for (const zero of [/Unassigned/, /Awaiting approval/, /Overdue cases/, /To file/])
        expect(within(block).queryByRole('link', { name: zero })).toBeNull();
      expect(await within(block).findByRole('link', { name: /Interview witness on 26-004101/ })).toHaveAttribute(
        'href',
        '/app/cases/c1',
      );
      expect(within(block).getByText(/overdue, due/)).toBeInTheDocument();
      expect(asked).toContain('case-counts');
    });

    it('shows a user without case.supervise only their own counts, not the agency queues', async () => {
      permissions = [...everything, 'case.read'];
      caseCounts = { mine: 2, toScreen: 4, unassigned: 7, awaitingApproval: 2, overdue: 3, stalled: 5, toFile: 1 };
      mount();
      const block = (await screen.findByRole('heading', { name: 'Work waiting' })).closest('section');
      if (!block) throw new Error('No work-waiting section');
      expect(within(block).getByRole('link', { name: /My cases/ })).toBeInTheDocument();
      for (const agency of [
        /To screen/,
        /Unassigned/,
        /Awaiting approval/,
        /Overdue cases/,
        /No recent activity/,
        /To file/,
      ])
        expect(within(block).queryByRole('link', { name: agency })).toBeNull();
    });

    it('shows nothing when every count is zero, and does not ask for tasks when there are none', async () => {
      permissions = withCases;
      mount();
      await waitFor(() => expect(asked).toContain('case-counts'));
      await new Promise((r) => setTimeout(r, 20));
      expect(screen.queryByRole('heading', { name: 'Work waiting' })).toBeNull();
      expect(asked).not.toContain('my-tasks');
    });

    it('cuts the next tasks to five', async () => {
      permissions = withCases;
      caseCounts = { myTasks: 8 };
      taskRows = Array.from({ length: 8 }, (_, n) => ({
        task: { id: `t${n}`, caseId: `c${n}`, typeLabel: `Task ${n}`, dueOn: '2026-12-01', isOverdue: false },
        incidentRecordNumber: n,
        incidentNum: `26-00${n}`,
      }));
      mount();
      await screen.findByRole('link', { name: /Task 0 on/ });
      expect(screen.getAllByRole('link', { name: /^Task \d on/ })).toHaveLength(5);
    });

    it('is not shown, and nothing is asked, without case.read', async () => {
      caseCounts = { mine: 3 };
      mount();
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('heading', { name: 'Work waiting' })).toBeNull();
      expect(asked).not.toContain('case-counts');
      expect(asked).not.toContain('my-tasks');
    });
  });

  it('re-reads both review queues when the user returns to Home, even while the cache is still fresh', async () => {
    awaiting = [report(1)];
    const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 60_000 } } });
    const first = render(
      <QueryClientProvider client={client}>
        <HomeScreen />
      </QueryClientProvider>,
    );
    expect(await screen.findByText('26-000001')).toBeInTheDocument();
    expect(asked.sort()).toEqual(['awaiting', 'returned']);

    first.unmount();
    asked.length = 0;
    awaiting = [];
    returned = [
      report(4, {
        returnComments: 'Missing witness',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      }),
    ];

    render(
      <QueryClientProvider client={client}>
        <HomeScreen />
      </QueryClientProvider>,
    );
    expect(await screen.findByText('Missing witness')).toBeInTheDocument();
    expect(screen.queryByText('26-000001')).toBeNull();
    expect(asked.sort()).toEqual(['awaiting', 'returned']);
  });
});
