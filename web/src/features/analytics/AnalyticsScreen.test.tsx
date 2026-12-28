// The analytics page with the router and the API replaced: each tile's figure, comparisons, note and report link (none
// where the server names no report), a withheld type named, the period in the URL, and the activity map's list: a
// record with no time entered reads as its date, never a placeholder midnight (Review "PR 4", item 19), the layers, and
// no map request for a reader without location.read. Then the charts: where the period's offenses happened, the last
// twelve months, each asked only of a reader of its records, and the records drawn over the beats where there is no map key.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AreaLayer } from '../../api/areaLayers';
import { ApiProblem } from '../../api/problems';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { Area } from '../geofile/api';
import type { AnalyticsHotSpots, AnalyticsMap, AnalyticsSummary } from './api';
import type { AnalyticsSearch } from './analyticsSearch';
import type { ReportParameters, ReportResult } from './charts';
import styles from './analytics.module.css';

type Nav = { search: (prev: AnalyticsSearch) => AnalyticsSearch; resetScroll?: boolean };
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
let mapsApiKey: string | null = null;
vi.mock('../../maps/mapSettings', () => ({
  mapSettingsQuery: {
    queryKey: ['map-settings'],
    queryFn: () => Promise.resolve({ mapsApiKey, startLatitude: 33, startLongitude: -96.7 }),
  },
}));
// Google's map is not loaded in a test: what matters here is when the page asks for it, and to fit itself anew.
vi.mock('./ActivityMap', () => ({
  ActivityMap: ({
    label,
    fitKey,
    instead,
  }: {
    label: string;
    fitKey: string;
    instead?: { onClosed: () => void; onFailed: (reason: string) => void; closeLabel: string };
  }) => (
    <div role="region" aria-label={label} data-fit={fitKey}>
      {instead ? (
        <>
          <button onClick={instead.onClosed}>{instead.closeLabel}</button>
          <button onClick={() => instead.onFailed('Google refused the key.')}>Fail the map</button>
        </>
      ) : (
        'Hide map'
      )}
    </div>
  ),
}));

// The agency's layers, their areas, and what each standard report answers; `runs` records what was asked.
let layers: AreaLayer[] = [];
let areas: Area[] = [];
let answers: Record<string, ReportResult> = {};
const runs: { key: string; parameters: ReportParameters }[] = [];
vi.mock('../../api/areaLayers', async (original) => ({
  ...(await original<typeof import('../../api/areaLayers')>()),
  areaLayersQuery: { queryKey: ['area-layers'], queryFn: () => Promise.resolve(layers) },
  layerAreasQuery: (layer: { id: string } | undefined) => ({
    queryKey: ['area-layers', layer?.id, 'areas'],
    queryFn: () => Promise.resolve(areas.map((a) => ({ ...a, geometry: null }))),
  }),
}));
vi.mock('../geofile/api', async (original) => ({
  ...(await original<typeof import('../geofile/api')>()),
  areaShapesQuery: (layerId: string, versionId: string | undefined) => ({
    queryKey: ['area-layers', layerId, 'shapes', versionId],
    queryFn: () => Promise.resolve(areas),
  }),
}));
let runsHold = false;
vi.mock('../reports/api', async (original) => ({
  ...(await original<typeof import('../reports/api')>()),
  reportRunQuery: (key: string, parameters: ReportParameters) => ({
    queryKey: ['reports', 'run', key, parameters],
    queryFn: () => {
      runs.push({ key, parameters });
      if (runsHold) return new Promise<ReportResult>(() => {});
      const answer = answers[key];
      return answer ? Promise.resolve(answer) : Promise.reject(new Error(`no answer for ${key}`));
    },
  }),
}));
vi.mock('../home/numbers', async (original) => ({
  ...(await original<typeof import('../home/numbers')>()),
  homeOffensesQuery: (from: string, to: string) => ({
    queryKey: ['home', 'numbers', 'offenses', from, to],
    queryFn: () => {
      runs.push({ key: 'offenses of the year', parameters: { from, to } as ReportParameters });
      if (runsHold) return new Promise<ReportResult>(() => {});
      const answer = answers['offenses of the year'];
      return answer ? Promise.resolve(answer) : Promise.reject(new Error('no answer for the offenses of the year'));
    },
  }),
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

const usualHotSpots: AnalyticsHotSpots = {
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

let hotSpots = usualHotSpots;
const mapsAsked: string[] = [];
let hotAsked = 0;
const hotFlags: boolean[][] = [];
let mapFails: boolean | Error = false;
let hotHold = false;
let hotFails = false;
vi.mock('./api', async (original) => {
  const actual = await original<typeof import('./api')>();
  return {
    ...actual,
    analyticsSummaryQuery: (period: string) => ({
      queryKey: ['analytics', 'summary', period],
      queryFn: () => Promise.resolve(summary),
    }),
    // The real query's own rules (what stays on screen while another kind is counted), with its read replaced.
    analyticsHotSpotsQuery: (enabled: boolean, includeArrests = false, includeCitations = false) => ({
      ...actual.analyticsHotSpotsQuery(enabled, includeArrests, includeCitations),
      queryFn: () => {
        hotAsked += 1;
        hotFlags.push([includeArrests, includeCitations]);
        if (hotFails) return Promise.reject(new Error('no answer'));
        return hotHold ? new Promise<AnalyticsHotSpots>(() => {}) : Promise.resolve(hotSpots);
      },
    }),
    analyticsMapQuery: (window: string) => ({
      queryKey: ['analytics', 'map', window],
      queryFn: () => {
        mapsAsked.push(window);
        return mapFails
          ? Promise.reject(mapFails === true ? new Error('too large') : mapFails)
          : Promise.resolve({ ...map, window: window as AnalyticsMap['window'] });
      },
    }),
  };
});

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
  mapsApiKey = null;
  layers = [];
  areas = [];
  answers = {};
  runs.length = 0;
  mapsAsked.length = 0;
  hotSpots = usualHotSpots;
  hotAsked = 0;
  hotFlags.length = 0;
  mapFails = false;
  hotHold = false;
  hotFails = false;
  runsHold = false;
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
  expect(
    screen.getByText(/^The agency has no boundaries to draw, and this jurisdiction has no map key/),
  ).toBeInTheDocument();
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

  // With the heat map on, the points are not read again, whatever window the URL then names, and the window is not
  // offered: its place says which days the squares count.
  const pointsAsked = mapsAsked.length;
  expect(screen.queryByRole('button', { name: /Window/ })).toBeNull();
  expect(screen.getByText('Window').closest('p')).toHaveTextContent('Window Last 28 days');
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
  // The squares counted so far stay until the new ones come, so nothing on the page empties or moves.
  expect(screen.getByRole('grid', { name: 'Hot-spot squares, most records first' })).toBeInTheDocument();
  expect(screen.queryByText(/Loading the heat map/)).toBeNull();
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

// A table as a report answers it: rows, the total row, the columns, and what the report says of its counting.
type Row = NonNullable<ReportResult['rows']>[number];
type Cell = Row['cells'][number];
const cell = (measure: string, value: number | null, column: string | null = null, lastYear?: number): Cell => ({
  measure,
  column,
  value,
  suppressed: false,
  priorPeriod: null,
  samePeriodLastYear: lastYear === undefined ? null : { value: lastYear, percentChange: null },
});
const table = (
  rows: Row[],
  total: Cell[],
  columns: { key: string; label: string }[] = [],
  captions: string[] = ['Counts include only the records you may open.'],
  said: { asOfUtc?: string; provisional?: boolean; refreshing?: boolean } = {},
) =>
  ({
    rows,
    columns,
    total: { key: 'total', label: 'Total', cells: total },
    measures: [],
    metadata: { from: '2026-11-25', to: '2026-12-01', asOfUtc: '2026-12-01T12:00:00', captions, ...said },
  }) as unknown as ReportResult;

/** The time a run was counted as the page writes it, in the agency's zone. */
const asOf = (utc: string) => `As of ${formatInstant(utcInstant(utc), 'America/Chicago', '24h')}.`;

const months = [
  { key: '202611', label: 'November 2026' },
  { key: '202612', label: 'December 2026' },
  { key: 'total', label: 'Total' },
];
const byMonth = (measure: string, november: number, december: number) => [
  cell(measure, november, '202611'),
  cell(measure, december, '202612'),
  cell(measure, november + december, 'total'),
];

const beat = (code: string, name: string, west: number, east: number): Area => ({
  code,
  name,
  parentCode: null,
  addressRanges: 0,
  box: { south: 33, north: 33.05, west, east },
  geometry: {
    type: 'MultiPolygon',
    coordinates: [
      [
        [
          [west, 33],
          [east, 33],
          [east, 33.05],
          [west, 33.05],
          [west, 33],
        ],
      ],
    ],
  },
});
const layer = (id: string, kind: string, name: string): AreaLayer => ({
  id,
  kind,
  name,
  parentLayerId: null,
  usableInPublicOutputs: false,
  version: 1,
  versions: 1,
  drafts: 0,
  inForceVersionId: `${id}-v1`,
});
const beatLayer = layer('22222222-2222-4222-8222-222222222222', 'Beat', 'Patrol beats');
const districtLayer = layer('11111111-1111-4111-8111-111111111111', 'District', 'Patrol districts');
const twoBeats = [beat('11', 'Park Blvd west', -96.75, -96.7), beat('12', 'Park Blvd east', -96.7, -96.65)];

it('draws where the offenses of the period happened, by beat, with an area that counted nothing', async () => {
  permissions = ['reports.run', 'incident.read', 'location.read'];
  layers = [districtLayer, beatLayer];
  areas = twoBeats;
  answers = {
    'offenses-by-period-and-area': table(
      [
        { key: '12', label: '12 (Park Blvd east)', cells: [cell('offenses', 4, null, 6)] },
        { key: 'none', label: 'No location', cells: [cell('offenses', 1, null, 0)] },
      ],
      [cell('offenses', 5)],
      [],
      ['Counts include only the records you may open.', 'Patrol beats: each record is in the area it happened in.'],
    ),
  };
  const { container } = mount({ period: 'Last28Days' });

  const where = await screen.findByRole('region', { name: 'Where it happened' });
  expect(within(where).getByText(/^5 offenses\. Last 28 days, Nov 25, 2026 to Dec 1, 2026\.$/)).toBeInTheDocument();
  // The beats are counted first, with the page's period and last year's.
  const asked = runs.find((r) => r.key === 'offenses-by-period-and-area')?.parameters;
  expect(asked).toMatchObject({
    relative: 'Last28Days',
    comparison: 'SamePeriodLastYear',
    rows: 'layer:22222222222242228222222222222222',
    columns: 'none',
  });
  // The drawing writes each beat's count, the one the report left out as none; the bars list the same.
  const drawing = await within(where).findByRole('img', { name: /^Offenses by area: Patrol beats, Last 28 days/ });
  expect(within(drawing).getByText('12 Park Blvd east: 4')).toBeInTheDocument();
  expect(within(drawing).getByText('11 Park Blvd west: 0')).toBeInTheDocument();
  const bars = within(where)
    .getAllByRole('listitem')
    .map((li) => li.textContent);
  expect(bars).toEqual([
    '12 (Park Blvd east) 6 last year 4',
    '11 (Park Blvd west) 0 last year 0',
    'No location 0 last year 1',
  ]);
  expect(within(where).getByText('Patrol beats: each record is in the area it happened in.')).toBeInTheDocument();
  expect(within(where).queryByText('Counts include only the records you may open.')).toBeNull();
  expect(within(where).getByRole('link', { name: 'See the report by area' })).toHaveAttribute(
    'href',
    '/app/reports/standard/offenses-by-period-and-area',
  );
  expect((await axe(container)).violations).toEqual([]);

  // Another layer is another run, by its own areas.
  const user = userEvent.setup();
  await user.click(within(where).getByRole('button', { name: /Areas/ }));
  await user.click(await screen.findByRole('option', { name: 'Patrol districts' }));
  await screen.findByText('Offenses by area: Patrol districts');
  expect(runs.filter((r) => r.key === 'offenses-by-period-and-area').at(-1)?.parameters.rows).toBe(
    'layer:11111111111141118111111111111111',
  );
});

it('keeps the areas the user chose when the period changes, and runs no other', async () => {
  const user = userEvent.setup();
  permissions = ['reports.run', 'incident.read', 'location.read'];
  layers = [districtLayer, beatLayer];
  areas = twoBeats;
  answers = { 'offenses-by-period-and-area': table([], [cell('offenses', 0)]) };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { rerender } = mount({}, client);
  await screen.findByText('Offenses by area: Patrol beats');
  await user.click(screen.getByRole('button', { name: /Areas/ }));
  await user.click(await screen.findByRole('option', { name: 'Patrol districts' }));
  await screen.findByText('Offenses by area: Patrol districts');
  runs.length = 0;
  rerender(
    <QueryClientProvider client={client}>
      <AnalyticsScreen search={{ period: 'Last28Days' }} />
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(runs).not.toEqual([]));
  // The chart that is read, not the one holding its place, which is no region.
  const where = await screen.findByRole('region', { name: 'Where it happened' });
  expect(within(where).getByText('Offenses by area: Patrol districts')).toBeInTheDocument();
  const byArea = runs.filter((r) => r.key === 'offenses-by-period-and-area').map((r) => r.parameters);
  expect(byArea.map((p) => [p.relative, p.rows])).toEqual([['Last28Days', 'layer:11111111111141118111111111111111']]);
});

it('writes no figure on a beat while offenses wait to be placed, and finds a beat whose code is in small letters', async () => {
  permissions = ['reports.run', 'incident.read', 'location.read'];
  layers = [beatLayer];
  areas = [beat('n1', 'North one', -96.75, -96.7), beat('n2', 'North two', -96.7, -96.65)];
  answers = {
    'offenses-by-period-and-area': table(
      [
        { key: 'N1', label: 'n1 (North one)', cells: [cell('offenses', 5)] },
        { key: 'not-placed', label: 'Area not worked out yet', cells: [cell('offenses', 200)] },
      ],
      [cell('offenses', 205)],
    ),
  };
  mount();
  const where = await screen.findByRole('region', { name: 'Where it happened' });
  const drawing = await within(where).findByRole('img', { name: /^Offenses by area: Patrol beats/ });
  expect(within(drawing).getByText('n1 North one: 5')).toBeInTheDocument();
  expect(within(drawing).getByText('n2 North two')).toBeInTheDocument();
  expect(within(where).getByText(/any area's count may be low\.$/)).toBeInTheDocument();
  expect(
    within(where)
      .getAllByRole('listitem')
      .map((li) => li.textContent),
  ).toEqual(['n1 (North one) 5', 'Area not worked out yet 200']);
});

it('draws nothing of a layer loaded as address ranges, which has no shapes', async () => {
  permissions = ['reports.run', 'incident.read', 'location.read'];
  layers = [beatLayer];
  areas = twoBeats.map((a) => ({ ...a, geometry: null, box: null, addressRanges: 3 }));
  answers = { 'offenses-by-period-and-area': table([], [cell('offenses', 0)]) };
  mount();
  const where = await screen.findByRole('region', { name: 'Where it happened' });
  expect(await within(where).findAllByRole('listitem')).toHaveLength(2);
  expect(
    await screen.findByText(/^Patrol beats has no boundaries to draw, and this jurisdiction has no map key/),
  ).toBeInTheDocument();
  expect(screen.queryByRole('img', { name: /^(Offenses by area|Drawing of)/ })).toBeNull();
});

it('counts nothing by area for a reader of no incidents, or an agency with no boundaries', async () => {
  layers = [beatLayer];
  areas = twoBeats;
  mount();
  await screen.findByRole('listitem', { name: 'Arrests' });
  expect(screen.queryByRole('region', { name: 'Where it happened' })).toBeNull();
  expect(runs).toEqual([]);
});

it('draws the last 12 months for a reader of each record type, and names what it leaves out', async () => {
  permissions = ['reports.run', 'incident.read', 'arrest.read', 'citation.read', 'case.read'];
  answers = {
    'arrests-by-charge': table([], [], months),
    'offenses of the year': table(
      [
        { key: '23C', label: '23C Shoplifting', cells: byMonth('offenses', 3, 5) },
        { key: '13B', label: '13B Simple Assault', cells: byMonth('offenses', 2, 1) },
      ],
      byMonth('offenses', 5, 6),
      months,
    ),
    clearance: table(
      [
        {
          key: 'Violent',
          label: 'Violent crime',
          cells: [cell('offenses', 5), cell('clearances.cohort', 2), cell('clearances.cohort-rate', 0.4)],
        },
      ],
      [],
    ),
    'case-workload': table(
      [],
      [cell('cases.open', 8, '0-30'), cell('cases.open', 1, '181+'), cell('cases.open', 9, 'total')],
      [
        { key: '0-30', label: '0 to 30 days' },
        { key: '181+', label: 'Over 180 days' },
        { key: 'total', label: 'Total' },
      ],
      ['Counts include only the records you may open.', 'Suspended cases are not open cases.'],
      { asOfUtc: '2026-12-01T09:00:00', provisional: true },
    ),
  };
  mount();

  const year = await screen.findByRole('region', { name: 'The last 12 months' });
  expect(await within(year).findByText('11 in the last 12 months')).toBeInTheDocument();
  expect(within(year).getByText('Offenses by month')).toBeInTheDocument();
  expect(within(year).getByText('Most reported offenses')).toBeInTheDocument();
  expect(await within(year).findByText('40.0%')).toBeInTheDocument();
  expect(within(year).getByText('2 of 5 cleared')).toBeInTheDocument();
  expect(await within(year).findByText('Open cases by age')).toBeInTheDocument();
  expect(within(year).getByText('Suspended cases are not open cases.')).toBeInTheDocument();
  // Two months of records make no line for the year before, and the page says so.
  expect(within(year).getByText(/No line for the year before yet/)).toBeInTheDocument();
  // The time is the oldest run's, and one provisional run makes them so.
  expect(within(year).getByText(/^As of /).textContent).toBe(asOf('2026-12-01T09:00:00'));
  expect(within(year).getByText(/^Provisional: /)).toBeInTheDocument();
  // Arrests that counted nothing have no chart and are not said to be withheld.
  expect(within(year).queryByText('Arrests by month')).toBeNull();
  expect(within(year).queryByText(/^Not included/)).toBeNull();
  expect(within(year).getByRole('link', { name: 'Clearance' })).toHaveAttribute(
    'href',
    '/app/reports/standard/clearance',
  );
  expect(within(year).queryByRole('link', { name: 'Arrests' })).toBeNull();
});

it('asks for no share cleared without both arrests and citations, nor for cases without incidents, and says so', async () => {
  permissions = ['reports.run', 'incident.read', 'arrest.read'];
  answers = {
    'offenses of the year': table([], [], months),
    'arrests-by-charge': table([], [], months),
  };
  const { unmount } = mount();
  const year = await screen.findByRole('region', { name: 'The last 12 months' });
  expect(
    await within(year).findByText(
      'Not included: clearances (your role cannot read citations); open cases (your role cannot read cases).',
    ),
  ).toBeInTheDocument();
  await vi.waitFor(() => expect(runs.map((r) => r.key).sort()).toEqual(['arrests-by-charge', 'offenses of the year']));
  unmount();

  runs.length = 0;
  permissions = ['reports.run', 'case.read'];
  mount();
  expect(
    await screen.findByText(/open cases \(your role cannot read the incidents they belong to\)/),
  ).toBeInTheDocument();
  expect(runs).toEqual([]);
});

it('says that nothing was counted to a reader of incidents alone', async () => {
  permissions = ['reports.run', 'incident.read'];
  answers = { 'offenses of the year': table([], [], months) };
  mount();
  expect(await screen.findByText('Nothing was counted in the last 12 months.')).toBeInTheDocument();
  expect(screen.getByText(/^Not included: arrests .*; clearances .*; open cases /)).toBeInTheDocument();
});

it('names the chart that could not be counted and still draws the others', async () => {
  permissions = ['reports.run', 'incident.read', 'arrest.read'];
  answers = {
    'offenses of the year': table(
      [{ key: '23C', label: '23C Shoplifting', cells: byMonth('offenses', 3, 5) }],
      byMonth('offenses', 3, 5),
      months,
    ),
  };
  mount();
  expect(await screen.findByText('Could not count the arrests')).toBeInTheDocument();
  expect(await screen.findByText('Offenses by month')).toBeInTheDocument();
  expect(screen.queryByText('Could not count the offenses')).toBeNull();
});

it('asks nothing again when midnight passes, and the new day when refreshed', async () => {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-11-30T18:00:00Z') });
  try {
    const user = userEvent.setup();
    permissions = ['reports.run', 'arrest.read', 'location.read'];
    answers = { 'arrests-by-charge': table([], [], months) };
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { rerender } = mount({}, client);
    await waitFor(() => expect(runs.map((r) => r.parameters.to)).toEqual(['2026-11-30']));
    vi.setSystemTime(new Date('2026-12-01T18:00:00Z'));
    rerender(
      <QueryClientProvider client={client}>
        <AnalyticsScreen search={{ window: 'Last28Days' }} />
      </QueryClientProvider>,
    );
    await waitFor(() => expect(mapsAsked).toContain('Last28Days'));
    expect(runs).toHaveLength(1);
    await user.click(screen.getByRole('button', { name: 'Refresh the last 12 months' }));
    await waitFor(() => expect(runs.map((r) => r.parameters.to)).toEqual(['2026-11-30', '2026-12-01']));
    expect(runs[1]?.parameters.from).toBe('2026-01-01');
  } finally {
    vi.useRealTimers();
  }
});

it('asks nothing of the year for a reader of no records, and names all it leaves out', async () => {
  mount();
  const year = await screen.findByRole('region', { name: 'The last 12 months' });
  expect(
    within(year).getByText(
      'Not included: offenses and clearances (your role cannot read incidents); arrests (your role cannot read arrests); open cases (your role cannot read cases).',
    ),
  ).toBeInTheDocument();
  expect(runs).toEqual([]);
});

it('draws the records over the beats where there is no map key, and lists the records of the mark chosen', async () => {
  const user = userEvent.setup();
  layers = [beatLayer];
  areas = twoBeats;
  mount();
  expect(
    await screen.findByRole('img', { name: 'Drawing of 3 records, last 7 days, over Patrol beats' }),
  ).toBeInTheDocument();
  expect(screen.queryByText(/listed without a map/)).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Arrest AR-2026-000002' }));
  const chosen = screen.getByRole('region', { name: 'The record chosen on the map' });
  expect(within(chosen).getByRole('link', { name: 'Arrest AR-2026-000002' })).toHaveAttribute(
    'href',
    '/app/arrests/22222222-2222-2222-2222-222222222222',
  );
  // A hidden layer's records leave the drawing with the list.
  await user.click(screen.getByRole('checkbox', { name: 'Arrests (1)' }));
  expect(screen.queryByRole('button', { name: 'Arrest AR-2026-000002' })).toBeNull();
});

it('stays where the reader is on the page, whatever is chosen under the map or above it', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByRole('grid', { name: /Records on the activity map/ });
  const heat = screen.getByRole('checkbox', { name: 'Heat map (hot spots)' });
  await user.click(heat);
  await user.click(heat);
  await user.click(await screen.findByRole('checkbox', { name: /^Arrests/ }));
  await user.click(screen.getByRole('button', { name: /Window/ }));
  await user.click(await screen.findByRole('option', { name: 'Last 90 days' }));
  await user.click(screen.getByRole('button', { name: /Period/ }));
  await user.click(await screen.findByRole('option', { name: 'Last 28 days' }));
  // A list's pages stand lower still.
  await user.click(screen.getByRole('button', { name: /Rows per page/ }));
  await user.click(await screen.findByRole('option', { name: '25' }));
  await user.click(heat);
  await screen.findByRole('grid', { name: 'Hot-spot squares, most records first' });
  await user.click(screen.getByRole('button', { name: /Rows per page/ }));
  await user.click(await screen.findByRole('option', { name: '25' }));
  expect(navigate).toHaveBeenCalledTimes(8);
  // The router goes to the top of the page unless it is told not to.
  for (const [nav] of navigate.mock.calls) expect(nav.resetScroll).toBe(false);
});

it('draws no squares over the beats until they are read, and leaves the records behind', async () => {
  const user = userEvent.setup();
  hotHold = true;
  layers = [beatLayer];
  areas = twoBeats;
  mount();
  await screen.findByRole('img', { name: /^Drawing of 3 records/ });
  await user.click(screen.getByRole('checkbox', { name: 'Heat map (hot spots)' }));
  expect(await screen.findByText('Loading the heat map…')).toBeInTheDocument();
  // The beats stay drawn, so the page keeps its height, with no record and no square on them.
  expect(screen.queryByRole('img', { name: /^Drawing of 3 records/ })).toBeNull();
  expect(screen.getByRole('img', { name: 'Drawing of Patrol beats' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /in this square|^Incident|^Arrest/ })).toBeNull();
});

it('with a map key, opens the street map by itself, and the drawing from its button', async () => {
  const user = userEvent.setup();
  mapsApiKey = 'a-key';
  layers = [beatLayer];
  areas = twoBeats;
  mount();
  expect(await screen.findByRole('region', { name: 'Map of 3 records, last 7 days' })).toBeInTheDocument();
  expect(screen.queryByRole('img', { name: /^Drawing of 3 records/ })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Show the drawing' }));
  expect(screen.getByRole('img', { name: /^Drawing of 3 records/ })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Show on the street map' }));
  expect(screen.getByRole('region', { name: 'Map of 3 records, last 7 days' })).toBeInTheDocument();
  expect(screen.queryByRole('img', { name: /^Drawing of 3 records/ })).toBeNull();
});

it('goes to the drawing, and says why, when the street map cannot load', async () => {
  const user = userEvent.setup();
  mapsApiKey = 'a-key';
  layers = [beatLayer];
  areas = twoBeats;
  mount();
  await screen.findByRole('region', { name: /^Map of 3 records/ });
  await user.click(screen.getByRole('button', { name: 'Fail the map' }));
  expect(screen.getByRole('img', { name: /^Drawing of 3 records/ })).toBeInTheDocument();
  expect(screen.getByText(/Google refused the key\. The drawing below shows the same records/)).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Show on the street map' }));
  expect(screen.queryByText(/Google refused the key/)).toBeNull();
});

it("lists a square's own records when it is chosen, from the window that holds its days", async () => {
  const user = userEvent.setup();
  layers = [beatLayer];
  areas = twoBeats;
  // Of the points map's records, this square holds the first incident and the arrest.
  hotSpots = {
    ...hotSpots,
    cells: [{ south: 33.019, west: -96.711, north: 33.031, east: -96.699, count: 1 }],
    minimumCount: 1,
  };
  mount();
  await screen.findByRole('img', { name: /^Drawing of 3 records/ });
  await user.click(screen.getByRole('checkbox', { name: 'Heat map (hot spots)' }));
  await user.click(await screen.findByRole('button', { name: '1 record in this square: press to list them' }));
  const chosen = await screen.findByRole('region', {
    name: '1 incident in the square chosen, Nov 4, 2026 to Dec 1, 2026',
  });
  // The arrest inside the square is not listed: arrests are not counted.
  expect(await within(chosen).findAllByRole('link')).toHaveLength(1);
  expect(within(chosen).getByRole('link', { name: 'Incident 26-000001' })).toBeInTheDocument();
  expect(within(chosen).getByRole('heading')).toHaveFocus();
  expect(mapsAsked).toEqual(['Last7Days', 'Last28Days']);
  // Refresh counts the squares again and reads the chosen one's records with them.
  await user.click(screen.getAllByRole('button', { name: 'Refresh' }).at(-1) as HTMLElement);
  await vi.waitFor(() => expect(mapsAsked).toEqual(['Last7Days', 'Last28Days', 'Last28Days']));
  expect(hotAsked).toBe(2);
  // The list's own button chooses a square too, for whoever cannot press it on the map, and brings the records back.
  const list = await screen.findByRole('button', { name: 'List the 1 incident' });
  await user.click(list);
  expect(screen.getByRole('heading', { name: /^1 incident in the square chosen/ })).toHaveFocus();
});

// A square holding the points map's first incident, shown where one record is enough.
const oneSquare: AnalyticsHotSpots = {
  ...usualHotSpots,
  cells: [{ south: 33.019, west: -96.711, north: 33.031, east: -96.699, count: 1 }],
  minimumCount: 1,
};

it('takes the focus to a list only when a choice makes it, not when the list comes back', async () => {
  const user = userEvent.setup();
  layers = [beatLayer];
  areas = twoBeats;
  hotSpots = oneSquare;
  mount();
  await user.click(await screen.findByRole('button', { name: 'Arrest AR-2026-000002' }));
  const heat = screen.getByRole('checkbox', { name: 'Heat map (hot spots)' });
  await user.click(heat);
  await user.click(heat);
  expect(await screen.findByRole('region', { name: 'The record chosen on the map' })).toBeInTheDocument();
  expect(heat).toHaveFocus();
  await user.click(heat);
  await user.click(await screen.findByRole('button', { name: 'List the 1 incident' }));
  const arrests = screen.getByRole('checkbox', { name: 'Arrests' });
  await user.click(arrests);
  await user.click(arrests);
  expect(await screen.findByRole('region', { name: /^1 incident in the square chosen/ })).toBeInTheDocument();
  expect(arrests).toHaveFocus();
});

it("reads a square's records again where they were read before the squares were counted", async () => {
  const user = userEvent.setup();
  hotSpots = oneSquare;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(['analytics', 'map', 'Last28Days'], { ...map, window: 'Last28Days' }, { updatedAt: 1 });
  mount({}, client);
  await user.click(await screen.findByRole('checkbox', { name: 'Heat map (hot spots)' }));
  await user.click(await screen.findByRole('button', { name: 'List the 1 incident' }));
  await vi.waitFor(() => expect(mapsAsked).toContain('Last28Days'));
});

it("lists a square's records anew, and leaves the street map as it is, when another kind is counted", async () => {
  const user = userEvent.setup();
  mapsApiKey = 'a-key';
  layers = [beatLayer];
  areas = twoBeats;
  hotSpots = { ...oneSquare, cells: [] };
  mount();
  await user.click(await screen.findByRole('checkbox', { name: 'Heat map (hot spots)' }));
  const streets = () => screen.getByRole('region', { name: /^Heat map of/ });
  await screen.findByRole('region', { name: 'Heat map of 0 hot-spot squares' });
  const unfitted = streets().dataset.fit;
  // The first squares to come are fitted, whichever kind brings them.
  hotSpots = { ...oneSquare, includesCitations: true, recordsInCells: 1 };
  await user.click(screen.getByRole('checkbox', { name: 'Citations' }));
  await screen.findByRole('region', { name: 'Heat map of 1 hot-spot square' });
  const fitted = streets().dataset.fit;
  expect(fitted).not.toBe(unfitted);
  await user.click(screen.getByRole('button', { name: 'List the 1 record' }));
  const chosen = await screen.findByRole('region', { name: /^1 record in the square chosen/ });
  expect(await within(chosen).findAllByRole('link')).toHaveLength(1);

  // The square holds an arrest too: its count, its list and what is read out follow, and the reader's zoom stays.
  hotSpots = {
    ...oneSquare,
    cells: oneSquare.cells.map((c) => ({ ...c, count: 2 })),
    includesArrests: true,
    includesCitations: true,
    recordsInCells: 2,
    asOfUtc: '2026-12-01T12:05:00',
  };
  const arrests = screen.getByRole('checkbox', { name: 'Arrests' });
  await user.click(arrests);
  const more = await screen.findByRole('region', { name: /^2 records in the square chosen/ });
  await vi.waitFor(() => expect(within(more).getAllByRole('link')).toHaveLength(2));
  expect(within(more).getByRole('link', { name: 'Arrest AR-2026-000002' })).toBeInTheDocument();
  expect(screen.getByText(/^2 records in 1 square of at least 1$/)).toHaveAttribute('role', 'status');
  expect(streets().dataset.fit).toBe(fitted);
  expect(arrests).toHaveFocus();
});

it('says the days were not counted when the heat map cannot be read', async () => {
  const user = userEvent.setup();
  hotFails = true;
  mount();
  await user.click(await screen.findByRole('checkbox', { name: 'Heat map (hot spots)' }));
  expect(await screen.findByText(/Could not load the heat map/)).toBeInTheDocument();
  expect(screen.getByText('Window').closest('p')).toHaveTextContent('Window Not counted');
  expect(screen.queryByText(/untick Arrests and Citations/)).toBeNull();
  // A count refused for another kind may answer without it.
  await user.click(screen.getByRole('checkbox', { name: 'Citations' }));
  expect(await screen.findByText(/untick Arrests and Citations/)).toBeInTheDocument();
});

it('counts every choice of kinds anew after Refresh, so two of them are never of different moments', async () => {
  const user = userEvent.setup();
  mount();
  await user.click(await screen.findByRole('checkbox', { name: 'Heat map (hot spots)' }));
  await screen.findByRole('grid', { name: 'Hot-spot squares, most records first' });
  const arrests = screen.getByRole('checkbox', { name: 'Arrests' });
  await user.click(arrests);
  await vi.waitFor(() => expect(hotAsked).toBe(2));
  // A choice counted already is not asked again.
  await user.click(arrests);
  await user.click(arrests);
  expect(hotAsked).toBe(2);
  await user.click(screen.getAllByRole('button', { name: 'Refresh' }).at(-1) as HTMLElement);
  await vi.waitFor(() => expect(hotAsked).toBe(3));
  await user.click(arrests);
  await vi.waitFor(() => expect(hotAsked).toBe(4));
  expect(hotFlags.at(-1)).toEqual([false, false]);
});

it('keeps the height under the heat map box when the activity map is refused', async () => {
  mapFails = true;
  mount();
  const refused = await screen.findByText(/Could not load the activity map/);
  expect(refused.closest(`.${styles.activity}`)).not.toBeNull();
});

it("says a square's records cannot be listed where the days hold more than the map lists", async () => {
  const user = userEvent.setup();
  hotSpots = oneSquare;
  mapFails = new ApiProblem(422, { code: 'report-too-large', detail: 'Choose a shorter window.' });
  mount();
  await user.click(await screen.findByRole('checkbox', { name: 'Heat map (hot spots)' }));
  await user.click(await screen.findByRole('button', { name: 'List the 1 incident' }));
  expect(await screen.findByText(/The square's records cannot be listed: the last 28 days/)).toBeInTheDocument();
  expect(screen.queryByText(/Choose a shorter window/)).toBeNull();
});

it('says why no square shows, how many were left out and what changes it', async () => {
  const user = userEvent.setup();
  hotSpots = { ...hotSpots, cells: [], recordsInCells: 0, cellsSuppressed: 9 };
  mount();
  await user.click(await screen.findByRole('checkbox', { name: 'Heat map (hot spots)' }));
  expect(await screen.findByText('No hot spots to show')).toBeInTheDocument();
  expect(screen.getByText(/No square of about 250 m held 5 or more incidents/)).toHaveTextContent(
    /9 squares held fewer and are left out.*An administrator can choose larger squares/,
  );
  expect(screen.queryByRole('grid', { name: /Hot-spot squares/ })).toBeNull();
  expect(screen.queryByText(/Press a square/)).toBeNull();
});

it('with a map key and no boundaries, opens the street map with no drawing to go to', async () => {
  mapsApiKey = 'a-key';
  mount();
  expect(await screen.findByRole('region', { name: 'Map of 3 records, last 7 days' })).toHaveTextContent('Hide map');
  expect(screen.queryByText(/listed without a map/)).toBeNull();
});

/** The titles of the charts holding a place: each is hidden from a screen reader, which hears "Counting…". */
const heldCharts = (container: HTMLElement) =>
  [...container.querySelectorAll('figure[aria-hidden="true"] figcaption > span:first-child')].map((t) => t.textContent);

it('holds a place for each chart the role may read while it is read, and none for one it may not', async () => {
  runsHold = true;
  permissions = ['reports.run', 'incident.read', 'arrest.read'];
  const { container } = mount();
  await vi.waitFor(() =>
    expect(heldCharts(container)).toEqual([
      'Offenses by month',
      'Most reported offenses',
      'Arrests by month',
      'What the arrests were for',
    ]),
  );
});

it('gives a chart’s place up when its run fails', async () => {
  // No run has an answer, so each is refused.
  permissions = ['reports.run', 'incident.read', 'arrest.read'];
  const { container } = mount();
  await screen.findByText(/Could not count the arrests/);
  await vi.waitFor(() => expect(heldCharts(container)).toEqual([]));
});
