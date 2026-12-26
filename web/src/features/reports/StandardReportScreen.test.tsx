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

it('codes with no comma between them do not run for every code', async () => {
  const user = userEvent.setup();
  mount({});
  const box = await screen.findByRole('textbox', { name: /Codes/ });
  await user.click(box);
  await user.paste('13A 13B 13C 220 23A 23B 23C');
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  expect(await screen.findByText(/Put a comma between codes/)).toBeInTheDocument();
  expect(navigate).not.toHaveBeenCalled();
  await user.clear(box);
  expect(screen.queryByText(/Put a comma between codes/)).toBeNull();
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

describe('counting some areas only', () => {
  const beats = '0f8fad5b-d9cb-469f-a165-70867728950e';
  const area = (code: string, name = code) => ({
    code,
    name,
    parentCode: null,
    addressRanges: 0,
    box: null,
    geometry: null,
  });
  let areas: unknown;
  beforeEach(() => {
    const [clearance] = catalog.standard;
    if (clearance) clearance.areaLayers = [{ id: beats, name: 'Patrol beats' }];
    areas = [area('12'), area('2', 'Lakeside'), area('11')];
    vi.stubGlobal('fetch', async (input: Request) => {
      const isAreas = input.url.endsWith('/areas');
      const layer = { id: beats, kind: 'Beat', name: 'Patrol beats', inForceVersionId: 'v1' };
      return new Response(JSON.stringify(isAreas ? areas : [layer]), {
        headers: { 'Content-Type': 'application/json' },
      });
    });
  });
  afterEach(() => {
    const [clearance] = catalog.standard;
    if (clearance) clearance.areaLayers = [];
  });
  const areasOf = async (user: ReturnType<typeof userEvent.setup>, choice: string) => {
    await user.click(await screen.findByRole('button', { name: /Areas/ }));
    await user.click(await screen.findByRole('option', { name: choice }));
  };

  it('a layer’s areas are ticked, as people count them, and one at least is asked for', async () => {
    const user = userEvent.setup();
    const { container } = mount({});
    await areasOf(user, 'Patrol beats');
    const group = await screen.findByRole('group', { name: 'Patrol beats' });
    expect(
      within(group)
        .getAllByRole('checkbox')
        .map((c) => c.closest('label')?.textContent),
    ).toEqual(['2 (Lakeside)', '11', '12']);
    expect((await axe(container)).violations).toEqual([]);
    // Without one the report would run for the whole agency.
    await user.click(screen.getByRole('button', { name: 'Run report' }));
    expect(await screen.findByText('Choose at least one, or choose the whole agency.')).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
    await user.click(within(group).getByRole('checkbox', { name: '11' }));
    expect(screen.queryByText('Choose at least one, or choose the whole agency.')).toBeNull();
    await user.click(within(group).getByRole('checkbox', { name: /Lakeside/ }));
    await user.click(screen.getByRole('button', { name: 'Run report' }));
    expect(navigate).toHaveBeenCalledWith({
      search: expect.objectContaining({ layer: beats, areas: ['11', '2'] }) as ReportSearch,
    });
  });

  it('an area whose code has a comma in it is one area', async () => {
    areas = [area('N'), area('N,1')];
    const user = userEvent.setup();
    mount({});
    await areasOf(user, 'Patrol beats');
    const box = await screen.findByRole('checkbox', { name: 'N,1' });
    await user.click(box);
    expect(box).toBeChecked();
    expect(screen.getAllByRole('checkbox')).toHaveLength(2);
    await user.click(screen.getByRole('button', { name: 'Run report' }));
    expect(navigate).toHaveBeenCalledWith({
      search: expect.objectContaining({ layer: beats, areas: ['N,1'] }) as ReportSearch,
    });
  });

  it('the address’s own are ticked when it opens, one that today’s boundaries no longer have among them', async () => {
    mount({ layer: beats, areas: ['11', '30'] });
    expect(await screen.findByRole('checkbox', { name: '11' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: '30 (earlier boundaries)' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: '12' })).not.toBeChecked();
    expect(runs).toEqual([expect.objectContaining({ areaLayerId: beats, areas: ['11', '30'] })]);
  });

  it('ZIP codes and cities are typed as before, and go without a layer', async () => {
    const user = userEvent.setup();
    mount({ layer: beats, areas: ['11'] });
    await areasOf(user, 'ZIP codes or cities');
    const box = screen.getByRole('textbox', { name: /ZIP codes or cities/ });
    // A beat's code is no ZIP code.
    expect(box).toHaveValue('');
    await user.type(box, '75074, Plano');
    await user.click(screen.getByRole('button', { name: 'Run report' }));
    expect(navigate).toHaveBeenCalledWith({
      search: expect.objectContaining({ layer: undefined, areas: ['75074', 'Plano'] }) as ReportSearch,
    });
  });

  it('more areas than the address can carry, or codes with no comma between them, do not run for the whole agency', async () => {
    areas = Array.from({ length: 31 }, (_, i) => area(String(i + 1)));
    const user = userEvent.setup();
    mount({});
    await areasOf(user, 'Patrol beats');
    const box = await screen.findByRole('textbox', { name: /Codes of Patrol beats/ });
    const codes = Array.from({ length: 31 }, (_, i) => String(i + 1));
    await user.click(box);
    await user.paste(codes.join(', '));
    await user.click(screen.getByRole('button', { name: 'Run report' }));
    expect(await screen.findByText('Give at most 30 areas. There are 31.')).toBeInTheDocument();
    await user.clear(box);
    await user.paste(codes.join(' '));
    await user.click(screen.getByRole('button', { name: 'Run report' }));
    expect(await screen.findByText(/Put a comma between areas/)).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
  });

  it('a layer of more areas than the server takes at once has its codes typed', async () => {
    areas = Array.from({ length: 31 }, (_, i) => area(String(i + 1)));
    const user = userEvent.setup();
    mount({});
    await areasOf(user, 'Patrol beats');
    await user.type(await screen.findByRole('textbox', { name: /Codes of Patrol beats/ }), '4, 5');
    await user.click(screen.getByRole('button', { name: 'Run report' }));
    expect(navigate).toHaveBeenCalledWith({
      search: expect.objectContaining({ layer: beats, areas: ['4', '5'] }) as ReportSearch,
    });
  });
});

it('a chart by a layer keeps the name the agency gave it', async () => {
  const rows = 'layer:0f8fad5bd9cb469fa16570867728950e';
  const { metadata } = result;
  result.metadata = { ...metadata, rows };
  mount({ rows });
  expect(await screen.findByText('Offenses by Patrol beats')).toBeInTheDocument();
  result.metadata = metadata;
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
