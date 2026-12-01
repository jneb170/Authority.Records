// The analytics page with the router and the API replaced: each tile's figure, comparisons, note and report link (none
// where the server names no report), a withheld type named, the period in the URL, and the activity map's list: a
// record with no time entered reads as its date, never a placeholder midnight (Review "PR 4", item 19), the layers, and
// no map request for a reader without location.read.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AnalyticsMap, AnalyticsSummary } from './api';
import type { AnalyticsSearch } from './analyticsSearch';

type Nav = { search: (prev: AnalyticsSearch) => AnalyticsSearch };
const navigate = vi.fn<(nav: Nav) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    params,
    className,
    'aria-label': label,
  }: {
    children: ReactNode;
    params?: { key?: string };
    className?: string;
    'aria-label'?: string;
  }) => (
    <a href={`/app/reports/standard/${params?.key ?? ''}`} className={className} aria-label={label}>
      {children}
    </a>
  ),
  useNavigate: () => navigate,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));
vi.mock('../../maps/mapSettings', () => ({
  mapSettingsQuery: {
    queryKey: ['map-settings'],
    queryFn: () => Promise.resolve({ mapsApiKey: null, startLatitude: 33, startLongitude: -96.7 }),
  },
}));

const parameters = {
  from: null,
  to: null,
  relative: 'Last7Days' as const,
  grouping: null,
  comparison: 'Both' as const,
  dateBasis: null,
  areas: [],
  owningUnitIds: [],
  codes: [],
  rows: 'charge',
  columns: 'none',
  measure: 'arrests',
  split: null,
};

const summary: AnalyticsSummary = {
  metadata: {
    title: 'Analytics',
    asOfUtc: '2026-12-01T12:00:00',
    from: '2026-11-25',
    to: '2026-12-01',
    provisional: true,
    refreshing: false,
    notIncluded: [{ what: 'Citations', reason: 'needs citation.read' }],
  },
  tiles: [
    {
      key: 'arrests',
      title: 'Arrests',
      measure: 'arrests',
      unit: 'Arrest',
      value: 12,
      priorPeriod: { value: 10, percentChange: 20 },
      samePeriodLastYear: { value: 4, percentChange: null },
      howCounted: 'Counts arrests past Draft.',
      report: { key: 'arrests-by-charge', parameters, row: null },
    },
    {
      key: 'incidents-open',
      title: 'Open incidents',
      measure: 'incidents.open-now',
      unit: 'Incident',
      value: 6,
      priorPeriod: null,
      samePeriodLastYear: null,
      howCounted: 'Counts open incidents now.',
      report: null,
    },
  ],
};

const map: AnalyticsMap = {
  window: 'Last7Days',
  from: '2026-11-25',
  to: '2026-12-01',
  asOfUtc: '2026-12-01T12:00:00',
  refreshing: false,
  notIncluded: [],
  markers: [
    {
      recordType: 'Incident',
      recordId: '11111111-1111-1111-1111-111111111111',
      recordNumber: 10001,
      label: '26-000001',
      lat: 33.02,
      lng: -96.7,
      date: '2026-11-30',
      atUtc: '2026-11-30T15:30:00',
      dateEstimated: false,
    },
    {
      recordType: 'Arrest',
      recordId: '22222222-2222-2222-2222-222222222222',
      recordNumber: 10002,
      label: 'AR-2026-000002',
      lat: 33.03,
      lng: -96.71,
      date: '2026-11-29',
      atUtc: null,
      dateEstimated: false,
    },
    {
      recordType: 'Incident',
      recordId: '33333333-3333-3333-3333-333333333333',
      recordNumber: 10003,
      label: '26-000003',
      lat: 33.04,
      lng: -96.72,
      date: '2026-11-28',
      atUtc: null,
      dateEstimated: true,
    },
  ],
};

const mapsAsked: string[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  analyticsSummaryQuery: (period: string) => ({
    queryKey: ['analytics', 'summary', period],
    queryFn: () => Promise.resolve(summary),
  }),
  analyticsMapQuery: (window: string) => ({
    queryKey: ['analytics', 'map', window],
    queryFn: () => {
      mapsAsked.push(window);
      return Promise.resolve(map);
    },
  }),
}));

const { AnalyticsScreen } = await import('./AnalyticsScreen');

function mount(search: AnalyticsSearch = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <AnalyticsScreen search={search} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  permissions = ['reports.run', 'location.read'];
  mapsAsked.length = 0;
  navigate.mockClear();
});

it('shows each tile with its comparisons, note and report, and names what it leaves out', async () => {
  const { container } = mount();
  const arrests = await screen.findByRole('listitem', { name: 'Arrests' });
  expect(within(arrests).getByText('12')).toBeInTheDocument();
  expect(within(arrests).getByText('arrests')).toBeInTheDocument();
  expect(within(arrests).getByText('Prior period: 10 (+20.0%)')).toBeInTheDocument();
  expect(within(arrests).getByText('Same period last year: 4')).toBeInTheDocument();
  expect(within(arrests).getByText('Counts arrests past Draft.')).toBeInTheDocument();
  expect(within(arrests).getByRole('link', { name: /See the report for arrests/ })).toHaveAttribute(
    'href',
    '/app/reports/standard/arrests-by-charge',
  );
  const open = screen.getByRole('listitem', { name: 'Open incidents' });
  expect(within(open).queryByRole('link')).toBeNull();
  expect(within(open).getByText('Now, at the time of reading.')).toBeInTheDocument();
  expect(screen.getByText('Citations: needs citation.read')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('lists the mapped records, a date-only one by its date, and hides a layer', async () => {
  const user = userEvent.setup();
  mount();
  const list = await screen.findByRole('grid', { name: /Records on the activity map/ });
  expect(within(list).getByText('Nov 30, 2026, 09:30 CST')).toBeInTheDocument();
  expect(within(list).getByText('Nov 29, 2026, time not entered')).toBeInTheDocument();
  expect(within(list).getByText('Nov 28, 2026, entered (when it occurred is unknown)')).toBeInTheDocument();
  expect(screen.getByText(/This jurisdiction has no map key/)).toBeInTheDocument();
  await user.click(screen.getByRole('checkbox', { name: 'Arrests (1)' }));
  expect(within(list).queryByText('Arrest AR-2026-000002')).toBeNull();
  expect(within(list).getByText('Incident 26-000001')).toBeInTheDocument();
});

it('puts the period in the URL', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByRole('listitem', { name: 'Arrests' });
  await user.click(screen.getByRole('button', { name: /Period/ }));
  await user.click(await screen.findByRole('option', { name: 'Year to date' }));
  const nav = navigate.mock.calls[0]?.[0];
  expect(nav?.search({ window: 'Last90Days' })).toEqual({ window: 'Last90Days', period: 'YearToDate' });
});

it('asks for no map without location.read, and says why', async () => {
  permissions = ['reports.run'];
  mount();
  await screen.findByRole('listitem', { name: 'Arrests' });
  expect(screen.getByText(/The activity map needs permission to read locations/)).toBeInTheDocument();
  expect(mapsAsked).toEqual([]);
});
