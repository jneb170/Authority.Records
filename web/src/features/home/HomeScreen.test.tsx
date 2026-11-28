// The home page with the session, the settings and its reads replaced: what each role is shown, and that a record type
// the user cannot read is not shown at all, nor asked for.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

let permissions: string[] = [];
const asked: string[] = [];
let awaiting: unknown[] = [];
let returned: unknown[] = [];
let failAwaiting = false;

vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    search,
    className,
  }: {
    children: ReactNode;
    to: string;
    search?: object;
    className?: string;
  }) => (
    <a
      className={className}
      href={`/app${to}${search && Object.keys(search).length ? `?${new URLSearchParams(search as Record<string, string>)}` : ''}`}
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
});

describe('the home page', () => {
  it('welcomes the user, offers a tile for each area and the queues, reads no record list, and passes axe', async () => {
    awaiting = [report(1)];
    const { container } = mount();
    expect(screen.getByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(screen.getByText('Demo Visitor 4041')).toBeInTheDocument();
    for (const area of ['Incidents', 'Arrests', 'Citations', 'Names'])
      expect(screen.getByRole('heading', { level: 3, name: area })).toBeInTheDocument();
    // A new citation is still the classic page's.
    expect(screen.getByRole('link', { name: 'New citation' })).toHaveAttribute('href', '/citations/create');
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
    // No counts or map of types the user cannot read, not even a link to them.
    expect(screen.queryByRole('heading', { name: 'Current records' })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Activity map' })).toBeNull();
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

  it('links to the classic home page for what the API has no route for yet, naming only types the user can read', () => {
    permissions = ['records.read', 'incident.read', 'citation.read'];
    mount();
    for (const title of ['Current records', 'Recent activity', 'Activity map'])
      expect(screen.getByRole('heading', { name: title })).toBeInTheDocument();
    expect(screen.getByText(/The counts of incidents and citations,/)).toBeInTheDocument();
    expect(screen.getByText(/The map of recent incidents and citations/)).toBeInTheDocument();
    for (const name of ['current records', 'recent activity', 'activity map'])
      expect(screen.getByRole('link', { name: new RegExp(`^Open the classic home page for ${name}`) })).toHaveAttribute(
        'href',
        '/',
      );
  });

  it('mentions only the 7-day counts when the user can read arrests alone', () => {
    permissions = ['records.read', 'arrest.read'];
    mount();
    expect(
      screen.getByText(/The counts of arrests, new in the past 7 days, are on the classic home page for now\./),
    ).toBeInTheDocument();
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
