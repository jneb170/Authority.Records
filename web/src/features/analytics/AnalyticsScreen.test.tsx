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
import type { AnalyticsHotSpots, AnalyticsMap, AnalyticsSummary } from './api';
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

const hotSpots: AnalyticsHotSpots = {
  cellMeters: 250,
  windowDays: 28,
  from: '2026-11-04',
  to: '2026-12-01',
  asOfUtc: '2026-12-01T12:00:00',
  refreshing: false,
  minimumCount: 5,
  cellsSuppressed: 3,
  recordsInCells: 17,
  recordsWithoutCoordinates: 2,
  unit: 'Records, one each',
  dateField: "Each record's own date: when an incident occurred, an arrest was made or a citation was issued",
  includesArrests: false,
  includesCitations: false,
  howCounted: 'Each square is about 250 metres on a side and counts the reportable incidents you may open.',
  notIncluded: [],
  cells: [
    { south: 33.01, west: -96.71, north: 33.0122, east: -96.7077, count: 12 },
    { south: 33.02, west: -96.7, north: 33.0222, east: -96.6977, count: 5 },
  ],
};

const mapsAsked: string[] = [];
let hotAsked = 0;
const hotFlags: boolean[][] = [];
let mapFails = false;
let hotHold = false;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  analyticsSummaryQuery: (period: string) => ({
    queryKey: ['analytics', 'summary', period],
    queryFn: () => Promise.resolve(summary),
  }),
  analyticsHotSpotsQuery: (enabled: boolean, includeArrests = false, includeCitations = false) => ({
    queryKey: ['analytics', 'hot-spots', includeArrests, includeCitations],
    queryFn: () => {
      hotAsked += 1;
      hotFlags.push([includeArrests, includeCitations]);
      return hotHold ? new Promise<AnalyticsHotSpots>(() => {}) : Promise.resolve(hotSpots);
    },
    enabled,
  }),
  analyticsMapQuery: (window: string) => ({
    queryKey: ['analytics', 'map', window],
    queryFn: () => {
      mapsAsked.push(window);
      return mapFails ? Promise.reject(new Error('too large')) : Promise.resolve(map);
    },
  }),
}));

const { AnalyticsScreen } = await import('./AnalyticsScreen');

function mount(
  search: AnalyticsSearch = {},
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } }),
) {
  return render(
    <QueryClientProvider client={client}>
      <AnalyticsScreen search={search} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  permissions = ['reports.run', 'location.read'];
  mapsAsked.length = 0;
  hotAsked = 0;
  hotFlags.length = 0;
  mapFails = false;
  hotHold = false;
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
  expect(within(list).getByText('Nov 28, 2026, reported or entered (when it occurred is unknown)')).toBeInTheDocument();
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

it('reads the heat map only when it is switched on, and says what it counts and what it leaves out', async () => {
  const user = userEvent.setup();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { container, rerender } = mount({}, client);
  await screen.findByRole('grid', { name: /Records on the activity map/ });
  expect(hotAsked).toBe(0);

  await user.click(screen.getByRole('checkbox', { name: 'Heat map (hot spots)' }));
  const squares = await screen.findByRole('grid', { name: 'Hot-spot squares, most records first' });
  expect(hotAsked).toBe(1);
  // The squares, with their counts: the shading on the map is never the only way to read one.
  expect(within(squares).getByText('12')).toBeInTheDocument();
  expect(within(squares).getByText('33.01000, -96.71000 to 33.01220, -96.70770')).toBeInTheDocument();
  expect(screen.getByText(/Records, one each\. Each record's own date: when an incident occurred/)).toBeInTheDocument();
  expect(screen.getByText(/Each square is about 250 metres/)).toBeInTheDocument();
  expect(screen.getByText(/squares of about 250 m/)).toBeInTheDocument();
  expect(screen.getByText(/17 records in 2 squares of at least 5/)).toBeInTheDocument();
  expect(screen.getByText(/3 squares held too few to show/)).toBeInTheDocument();
  expect(screen.getByText(/2 records have no place on the map/)).toBeInTheDocument();
  // The record list gives way to the squares.
  expect(screen.queryByRole('grid', { name: /Records on the activity map/ })).toBeNull();
  expect((await axe(container)).violations).toEqual([]);

  // With the heat map on, the points are not read again, whatever window the URL then names, and the window is not offered.
  const pointsAsked = mapsAsked.length;
  expect(screen.queryByRole('button', { name: /Window/ })).toBeNull();
  rerender(
    <QueryClientProvider client={client}>
      <AnalyticsScreen search={{ window: 'Last90Days' }} />
    </QueryClientProvider>,
  );
  await screen.findByRole('grid', { name: 'Hot-spot squares, most records first' });
  expect(mapsAsked.length).toBe(pointsAsked);

  await user.click(screen.getByRole('checkbox', { name: 'Heat map (hot spots)' }));
  expect(await screen.findByRole('grid', { name: /Records on the activity map/ })).toBeInTheDocument();
});

it('keeps the heat map available when the points map cannot load, and Refresh then reads the squares', async () => {
  const user = userEvent.setup();
  mapFails = true;
  mount();
  // The points map failed (for example, too many records to list), yet the heat map is offered and works.
  await user.click(await screen.findByRole('checkbox', { name: 'Heat map (hot spots)' }));
  await screen.findByRole('grid', { name: 'Hot-spot squares, most records first' });
  expect(hotAsked).toBe(1);

  // Refresh in heat mode reads the squares again, not the points.
  const pointsAsked = mapsAsked.length;
  await user.click(screen.getAllByRole('button', { name: 'Refresh' }).at(-1) as HTMLElement);
  await vi.waitFor(() => expect(hotAsked).toBe(2));
  expect(mapsAsked.length).toBe(pointsAsked);
});

it('counts incidents only by default, and asks for arrests or citations only when they are ticked', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByRole('grid', { name: /Records on the activity map/ });
  await user.click(screen.getByRole('checkbox', { name: 'Heat map (hot spots)' }));
  await screen.findByRole('grid', { name: 'Hot-spot squares, most records first' });
  expect(hotFlags).toEqual([[false, false]]);
  expect(screen.getByRole('checkbox', { name: 'Arrests' })).not.toBeChecked();
  expect(screen.getByRole('checkbox', { name: 'Citations' })).not.toBeChecked();

  expect(screen.queryByText(/police-initiated/)).toBeNull();
  // The caveat shows at once, while the squares are still being read, and does not wait for the server's text.
  hotHold = true;
  await user.click(screen.getByRole('checkbox', { name: 'Arrests' }));
  expect(await screen.findByText(/Arrests and citations are police-initiated/)).toBeInTheDocument();
  expect(screen.getByText(/Loading the heat map/)).toBeInTheDocument();
  await vi.waitFor(() =>
    expect(hotFlags).toEqual([
      [false, false],
      [true, false],
    ]),
  );
  hotHold = false;
  await user.click(screen.getByRole('checkbox', { name: 'Citations' }));
  await vi.waitFor(() => expect(hotFlags.at(-1)).toEqual([true, true]));
});
