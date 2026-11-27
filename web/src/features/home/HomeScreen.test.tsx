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
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  awaitingReviewQuery: {
    queryKey: ['awaiting'],
    queryFn: () => {
      asked.push('awaiting');
      return failAwaiting ? Promise.reject(new Error('down')) : Promise.resolve(page(awaiting));
    },
  },
  returnedToMeQuery: {
    queryKey: ['returned'],
    queryFn: () => {
      asked.push('returned');
      return Promise.resolve(page(returned));
    },
  },
  openIncidentCountQuery: {
    queryKey: ['open'],
    queryFn: () => {
      asked.push('open');
      return Promise.resolve(42);
    },
  },
  citationsNeedingCorrectionCountQuery: {
    queryKey: ['correction'],
    queryFn: () => {
      asked.push('correction');
      return Promise.resolve(3);
    },
  },
}));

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
  it('welcomes the user, shows the exact counts, a tile for each area, and passes axe', async () => {
    awaiting = [report(1)];
    const { container } = mount();
    expect(screen.getByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(screen.getByText('Demo Visitor 4041')).toBeInTheDocument();
    expect(await screen.findByText('42')).toBeInTheDocument();
    expect(screen.getByText('3')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Open in total/ })).toHaveAttribute('href', '/app/incidents?status=Open');
    expect(screen.getByRole('link', { name: /lacking what a citation must carry/ })).toHaveAttribute(
      'href',
      '/app/citations?issued=correction',
    );
    for (const area of ['Incidents', 'Arrests', 'Citations', 'Names'])
      expect(screen.getByRole('heading', { level: 3, name: area })).toBeInTheDocument();
    // A new citation is still the classic page's.
    expect(screen.getByRole('link', { name: 'New citation' })).toHaveAttribute('href', '/citations/create');
    expect(screen.getByRole('link', { name: 'New arrest' })).toHaveAttribute('href', '/app/arrests/new');
    expect(await screen.findByRole('heading', { name: 'Reports needing you' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows no tile, count or queue for a record type the user cannot read, and asks for none', async () => {
    permissions = ['records.read', 'name.read'];
    mount();
    expect(screen.getByRole('heading', { level: 3, name: 'Names' })).toBeInTheDocument();
    for (const area of ['Incidents', 'Arrests', 'Citations'])
      expect(screen.queryByRole('heading', { level: 3, name: area })).toBeNull();
    expect(screen.queryByText('Open incidents')).toBeNull();
    expect(screen.queryByText('Issued citations needing correction')).toBeNull();
    expect(screen.queryByText(/New records, past 7 days/)).toBeNull();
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

    // An author who may not approve is not asked for the awaiting queue (the route would refuse).
    asked.length = 0;
    permissions = ['records.read', 'incident.read', 'incident.write'];
    mount();
    await screen.findAllByRole('grid', { name: 'Reports returned to me' });
    expect(asked).not.toContain('awaiting');
  });

  it('shows no review section when both queues are empty, and says so when one could not be read', async () => {
    mount();
    await screen.findByText('42');
    expect(screen.queryByRole('heading', { name: 'Reports needing you' })).toBeNull();
    failAwaiting = true;
    mount();
    expect(await screen.findByText(/Could not load the review queues/)).toBeInTheDocument();
  });

  it('links to the classic home page for what the API has no route for yet', () => {
    mount();
    for (const title of ['Recent activity', 'Activity map'])
      expect(screen.getByRole('heading', { name: title })).toBeInTheDocument();
    const classic = screen.getAllByRole('link', { name: /classic home page/ });
    expect(classic.length).toBe(3);
    for (const link of classic) expect(link).toHaveAttribute('href', '/');
  });
});
