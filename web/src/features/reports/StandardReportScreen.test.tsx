// A standard report with the router and the API replaced: the run's figures in a chart and tables, a link to the rows of
// each figure the server lists (a count, its comparisons, a rate's two counts; none for a zero), comparisons, "n/a" never 0, a part withheld named, the notes, Print and Export
// only to holders of records.print and records.export, the filters put in the URL only on Run, and a refusal shown as
// the server words it.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { ReportCatalog, ReportParameters, ReportResult } from './api';
import { reportSearch, type ReportSearch } from './reportSearch';

type Nav = { search: ReportSearch };
const navigate = vi.fn<(nav: Nav) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, search, className }: { children: ReactNode; search?: object; className?: string }) => (
    <a
      href={`/app/x?${new URLSearchParams(JSON.parse(JSON.stringify(search ?? {}))).toString()}`}
      className={className}
    >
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

const catalog: ReportCatalog = {
  // The builder's sources (PR 7), for a holder of reports.build: none here.
  sources: [],
  standard: [
    {
      key: 'clearance',
      version: 1,
      title: 'Clearance rates',
      question: 'What share of offenses do we clear, and how?',
      route: 'standard',
      rows: [
        { key: 'category', label: 'FBI category' },
        { key: 'code', label: 'Offense' },
        // A layer of the agency's own areas, by the key and the name the server gives it (roadmap 1.12, D24).
        { key: 'layer:0f8fad5bd9cb469fa16570867728950e', label: 'Patrol beats' },
      ],
      columns: [
        { key: 'none', label: 'None' },
        { key: 'period', label: 'Period' },
      ],
      measures: [{ key: 'clearances.rate', label: 'Offenses, clearances and rates' }],
      splits: [],
      dateBases: [],
      defaultGrouping: 'Year',
      takesAreas: true,
      areaLayers: [],
      codesAre: 'NIBRS Group A offense codes',
    },
  ],
  measures: [
    {
      key: 'offenses',
      title: 'Offenses',
      unit: 'Offense',
      kind: 'Count',
      atRunTime: false,
      howCounted: 'Counts offenses.',
    },
    {
      key: 'clearances.rate',
      title: 'Clearance rate',
      unit: 'Offense',
      kind: 'Rate',
      atRunTime: false,
      howCounted: 'A rate.',
    },
  ],
};

const result: ReportResult = {
  metadata: {
    title: 'Clearance rates',
    asOfUtc: '2026-12-01T12:00:00',
    from: '2026-01-01',
    to: '2026-12-01',
    comparison: 'PriorPeriod',
    howCounted: [{ measure: 'offenses', text: 'Counts offenses, Group A only.' }],
    provisional: true,
    refreshing: false,
    recordsCounted: 14,
    dateEstimated: 2,
    waitingForReview: 1,
    notIncluded: [{ what: 'Clearances by arrest', reason: 'needs arrest.read' }],
    captions: ['Counts include only the records you may open.'],
    rows: 'category',
    columns: null,
    grouping: null,
    dateBasis: null,
    rowsOverlap: false,
  },
  columns: [],
  measures: [
    { key: 'offenses', title: 'Offenses', unit: 'Offense' },
    { key: 'clearances.rate', title: 'Clearance rate', unit: 'Offense' },
  ],
  rows: [
    {
      key: 'Violent',
      label: 'Violent crime',
      cells: [
        { measure: 'offenses', column: null, value: 12, priorPeriod: { value: 10, percentChange: 20 } },
        { measure: 'clearances.rate', column: null, value: 0.25 },
      ],
    },
    {
      key: 'Property',
      label: 'Property crime',
      cells: [
        { measure: 'offenses', column: null, value: 0, priorPeriod: { value: 3, percentChange: null } },
        { measure: 'clearances.rate', column: null, value: null },
      ],
    },
  ],
  total: {
    key: 'total',
    label: 'Total',
    cells: [
      { measure: 'offenses', column: null, value: 12 },
      { measure: 'clearances.rate', column: null, value: 0.25 },
    ],
  },
};

let failure: unknown;
const runs: ReportParameters[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  reportCatalogQuery: { queryKey: ['reports', 'catalog'], queryFn: () => Promise.resolve(catalog) },
  reportRunQuery: (key: string, parameters: ReportParameters) => ({
    queryKey: ['reports', 'run', key, parameters],
    queryFn: () => {
      runs.push(parameters);
      return failure ? Promise.reject(failure) : Promise.resolve(result);
    },
  }),
}));

const { StandardReportScreen } = await import('./StandardReportScreen');

function mount(search: ReportSearch = {}, key = 'clearance') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <StandardReportScreen reportKey={key} search={search} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  permissions = ['reports.run', 'location.read'];
  failure = undefined;
  runs.length = 0;
  navigate.mockClear();
});

it("shows the figures and links each to its rows: a count, its comparisons and a rate's counts, never a zero", async () => {
  const { container } = mount();
  const table = await screen.findByRole('table', { name: 'Clearance rates' });
  const violent = within(table).getByRole('row', { name: /Violent crime/ });
  const link = within(violent).getByRole('link', { name: '12, list the records counted' });
  expect(link.getAttribute('href')).toContain('cellMeasure=offenses');
  expect(link.getAttribute('href')).toContain('cellRow=Violent');
  expect(within(violent).getByText('25.0%')).toBeInTheDocument();
  expect(within(violent).getByText('Prior: 10 (+20.0%)')).toBeInTheDocument();
  // The run's own dates go with the link, so the rows listed are those of the figure clicked.
  expect(link.getAttribute('href')).toContain('runFrom=2026-01-01');
  // A rate lists its two counts.
  expect(within(violent).getByRole('link', { name: 'First count, list its records' }).getAttribute('href')).toContain(
    'cellPart=Numerator',
  );
  expect(within(violent).getByRole('link', { name: 'second count, list its records' }).getAttribute('href')).toContain(
    'cellPart=Denominator',
  );
  // A zero lists nothing, and neither does a rate with nothing counted; the prior period's 3 lists its rows.
  const property = within(table).getByRole('row', { name: /Property crime/ });
  expect(within(property).getByText('n/a')).toBeInTheDocument();
  const links = within(property).getAllByRole('link');
  expect(links).toHaveLength(1);
  expect(links[0]).toHaveAccessibleName('Prior: 3, list the records counted');
  expect(links[0]?.getAttribute('href')).toContain('cellPeriod=PriorPeriod');
  // The total row's figure lists every row's records.
  const total = within(table).getByRole('row', { name: /Total/ });
  expect(within(total).getByRole('link', { name: '12, list the records counted' }).getAttribute('href')).not.toContain(
    'cellRow',
  );
  expect((await axe(container)).violations).toEqual([]);
});

it('says what it leaves out and how it counts', async () => {
  mount();
  await screen.findByRole('table', { name: 'Clearance rates' });
  expect(screen.getByText('Clearances by arrest: needs arrest.read')).toBeInTheDocument();
  expect(screen.getByText('Counts include only the records you may open.')).toBeInTheDocument();
  expect(screen.getByText(/Provisional/)).toBeInTheDocument();
  expect(screen.getByText(/1 counted report is waiting for review again/)).toBeInTheDocument();
  expect(screen.getByText(/2 counted records are dated by when reported \(else entered\)/)).toBeInTheDocument();
  // The notes the printed report carries about reading its figures.
  expect(screen.getByText(/A rate is its first count as a share of its second/)).toBeInTheDocument();
  expect(
    screen.getByText(/A percent change is shown only against an earlier figure of 10 or more/),
  ).toBeInTheDocument();
  expect(screen.queryByText(/A record can sit in more than one row/)).toBeNull();
  const notes = screen.getByRole('region', { name: 'How this is counted' });
  expect(within(notes).getByText('Counts offenses, Group A only.')).toBeInTheDocument();
  // The chart is of the first measure by row, with the drill-down on its bars.
  expect(screen.getByText('Offenses by FBI category')).toBeInTheDocument();
});

it('offers Print and Export only to their holders', async () => {
  mount();
  await screen.findByRole('table', { name: 'Clearance rates' });
  expect(screen.queryByRole('button', { name: /Print/ })).toBeNull();
  expect(screen.queryByRole('button', { name: /Export/ })).toBeNull();
});

it('offers Print and Export to holders of records.print and records.export', async () => {
  permissions = ['reports.run', 'records.print', 'records.export'];
  mount();
  await screen.findByRole('table', { name: 'Clearance rates' });
  expect(screen.getByRole('button', { name: /Print/ })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /Export to CSV/ })).toBeInTheDocument();
  // Without location.read, no area filter: the server would refuse one.
  expect(screen.queryByRole('textbox', { name: /Areas/ })).toBeNull();
});

it('runs with the URL as it is, and puts the filters in the URL only on Run', async () => {
  const user = userEvent.setup();
  mount({ period: 'Last28Days', rows: 'code' });
  await screen.findByRole('table', { name: 'Clearance rates' });
  expect(runs).toEqual([expect.objectContaining({ relative: 'Last28Days', rows: 'code', comparison: 'None' })]);
  await user.type(screen.getByRole('textbox', { name: /Codes/ }), '13a, 220');
  expect(navigate).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  expect(navigate).toHaveBeenCalledWith({
    search: expect.objectContaining({ period: 'Last28Days', rows: 'code', codes: ['13A', '220'] }) as ReportSearch,
  });
});

it("runs by a layer of the agency's own areas, which the catalog offers among the rows", async () => {
  const user = userEvent.setup();
  mount({});
  await screen.findByRole('table', { name: 'Clearance rates' });
  await user.click(screen.getByRole('button', { name: /Rows/ }));
  await user.click(await screen.findByRole('option', { name: 'Patrol beats' }));
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  const rows = 'layer:0f8fad5bd9cb469fa16570867728950e';
  expect(navigate).toHaveBeenCalledWith({ search: expect.objectContaining({ rows }) as ReportSearch });
  // The address keeps it: a key too long for it would fall back to the first choice without a word.
  expect(reportSearch.parse({ rows }).rows).toBe(rows);
});

it('runs again, without a new URL, when Run is pressed with the filters as they are', async () => {
  const user = userEvent.setup();
  // The catalog's link names no period; Run writes the default out, which is the same run.
  mount({});
  await screen.findByRole('table', { name: 'Clearance rates' });
  expect(runs).toHaveLength(1);
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  await screen.findByRole('table', { name: 'Clearance rates' });
  await vi.waitFor(() => expect(runs).toHaveLength(2));
  expect(navigate).not.toHaveBeenCalled();
});

it('keeps the filter form, and the focus, after its own Run; a change from outside it shows the new filters', async () => {
  const user = userEvent.setup();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = (search: ReportSearch) => (
    <QueryClientProvider client={client}>
      <StandardReportScreen reportKey="clearance" search={search} />
    </QueryClientProvider>
  );
  const { rerender } = render(view({ period: 'Last28Days' }));
  await screen.findByRole('table', { name: 'Clearance rates' });
  await user.type(screen.getByRole('textbox', { name: /Codes/ }), '13a');
  const run = screen.getByRole('button', { name: 'Run report' });
  await user.click(run);
  const sent = navigate.mock.calls[0]?.[0].search;
  expect(sent).toMatchObject({ period: 'Last28Days', codes: ['13A'] });
  // The router answers with the URL the form asked for: the form is the same one, and the Run button keeps the focus.
  rerender(view(sent ?? {}));
  await screen.findByRole('table', { name: 'Clearance rates' });
  expect(screen.getByRole('button', { name: 'Run report' })).toBe(run);
  expect(run).toHaveFocus();
  // Back to the first URL: the form shows its filters, not what was typed since.
  rerender(view({ period: 'Last28Days' }));
  await vi.waitFor(() => expect(screen.getByRole('textbox', { name: /Codes/ })).toHaveValue(''));
});

it('asks for both chosen dates before running', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByRole('table', { name: 'Clearance rates' });
  await user.click(screen.getByRole('button', { name: /Period/ }));
  await user.click(await screen.findByRole('option', { name: 'Dates I choose' }));
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  expect(navigate).not.toHaveBeenCalled();
  expect(screen.getByText('Enter the first day.')).toBeInTheDocument();
});

it('shows a refusal as the server words it', async () => {
  failure = new ApiProblem(503, {
    code: 'report-facts-building',
    title: 'Not ready',
    detail: "The agency's figures are being built for the first time.",
  });
  mount();
  expect(await screen.findByText("The agency's figures are being built for the first time.")).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
});

it('says so for a report the reader may not run', async () => {
  mount({}, 'citations-by-officer');
  expect(await screen.findByRole('heading', { name: 'Report not found' })).toBeInTheDocument();
  expect(runs).toEqual([]);
});
