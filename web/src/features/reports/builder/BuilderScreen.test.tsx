// The builder with the router and the API replaced: nothing runs until Run; a new definition runs as a definition, a
// saved report as itself until it is changed; what is missing is said before anything is sent, and a 400 beside its
// section; a figure lists its records under the report; Save, Save as, Share and Delete only where the server would take
// them (mayChange, mayUnshareOrDelete, reports.build); a definition with withheld values is shown, never edited or
// copied; a stale save keeps the edits and offers the newest version. Officers and investigators are chosen from the
// list of those on the records the reader may open, read only once a filter on them is shown (it is audited), and a
// saved report's charges are named by their ids.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { ReportCatalog, ReportCellReference, ReportParameters, ReportResult } from '../api';
import type { BuilderReference, ReportRecordsPage, SavedReport, SaveReportRequest, ShareRequest } from './api';

const navigate = vi.fn<(nav: object) => Promise<void>>(() => Promise.resolve());
let routerState: Record<string, unknown> = {};
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, className }: { children: ReactNode; className?: string }) => (
    <a href="/app/x" className={className}>
      {children}
    </a>
  ),
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
  useRouterState: ({
    select,
  }: {
    select: (s: { location: { pathname: string; state: Record<string, unknown> } }) => unknown;
  }) => select({ location: { pathname: '/reports/saved/r1', state: routerState } }),
}));
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
let permissions: string[] = [];
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));

const catalog: ReportCatalog = {
  standard: [],
  measures: [
    { key: 'incidents', title: 'Incidents', unit: 'Incident', kind: 'Count', atRunTime: false, howCounted: 'Counts.' },
    { key: 'citations', title: 'Citations', unit: 'Citation', kind: 'Count', atRunTime: false, howCounted: 'Counts.' },
    { key: 'cases', title: 'Cases', unit: 'Case', kind: 'Count', atRunTime: false, howCounted: 'Counts.' },
  ],
  sources: [
    {
      key: 'incidents',
      label: 'Incidents',
      grain: 'One row per incident',
      dateFields: [{ key: 'occurred', label: 'Occurred', describes: 'when it occurred' }],
      measures: ['incidents'],
      fields: [
        {
          key: 'status',
          label: 'Status',
          uses: 'Dimension, Filter, Row',
          publicSafe: true,
          multiValued: false,
          byNameOnly: false,
          values: [
            { key: 'Open', label: 'Open' },
            { key: 'Closed', label: 'Closed' },
          ],
          valuesAre: null,
        },
        {
          key: 'zip',
          label: 'ZIP code',
          uses: 'Dimension, Filter, Row',
          publicSafe: false,
          multiValued: false,
          byNameOnly: false,
          values: null,
          valuesAre: 'ZIP codes of five digits',
        },
      ],
    },
    {
      key: 'violations',
      label: 'Violations',
      grain: 'One row per issued citation and charge',
      dateFields: [{ key: 'issue-date', label: 'Issue date', describes: 'the issue date' }],
      measures: ['citations'],
      fields: [
        {
          key: 'officer',
          label: 'Officer on the citation (D16)',
          uses: 'Dimension, Filter, Row',
          publicSafe: false,
          multiValued: false,
          byNameOnly: true,
          values: null,
          valuesAre: 'Officer keys',
        },
        {
          key: 'charge',
          label: 'Charge',
          uses: 'Dimension, Filter, Row',
          publicSafe: false,
          multiValued: false,
          byNameOnly: false,
          values: null,
          valuesAre: 'Charge ids of the catalog',
        },
      ],
    },
    {
      key: 'cases',
      label: 'Cases',
      grain: 'One row per case',
      dateFields: [{ key: 'opened', label: 'Opened', describes: 'the date the case was opened' }],
      measures: ['cases'],
      fields: [
        {
          key: 'investigator',
          label: 'Investigator',
          uses: 'Dimension, Filter, Row',
          publicSafe: false,
          multiValued: false,
          byNameOnly: true,
          values: null,
          valuesAre: 'User ids',
        },
      ],
    },
  ],
};

/** A saved report of violations filtered on two officers (one the list no longer holds) and a charge. */
const byOfficer = (over: Partial<SavedReport> = {}) =>
  savedReport({
    name: 'Violations by officer',
    definition: {
      source: 'violations',
      output: 'Table',
      rows: [],
      columns: null,
      measures: ['citations'],
      filters: [
        { field: 'officer', values: ['name:n1', 'badge:GONE'] },
        { field: 'charge', values: ['c1'] },
      ],
      rowFields: [],
      dateField: 'issue-date',
      sortBy: null,
      sortDescending: false,
    },
    ...over,
  });

let hiddenSources: string[] = [];
let officerReads = 0;
let investigatorReads = 0;
const chargeLabelReads: string[][] = [];
const officerNameReads: string[][] = [];
/** An investigator's key: their user id. */
const detective = 'aaaaaaaa-0000-4000-8000-000000000001';
const investigatorNameReads: string[][] = [];

const result: ReportResult = {
  metadata: {
    title: 'Custom report: Incidents',
    asOfUtc: '2026-12-01T12:00:00',
    from: '2026-01-01',
    to: '2026-12-01',
    comparison: 'None',
    howCounted: [{ measure: 'incidents', text: 'Counts incidents.' }],
    provisional: false,
    refreshing: false,
    recordsCounted: 11,
    dateEstimated: 0,
    waitingForReview: 0,
    notIncluded: [],
    captions: ['Counts include only the records you may open.'],
    rows: 'status',
    columns: 'none',
    grouping: null,
    dateBasis: 'Occurred',
    rowsOverlap: false,
  },
  columns: [],
  measures: [{ key: 'incidents', title: 'Incidents', unit: 'Incident' }],
  rows: [
    { key: 'Open', label: 'Open', cells: [{ measure: 'incidents', column: null, value: 6 }] },
    { key: 'Closed', label: 'Closed', cells: [{ measure: 'incidents', column: null, value: 5 }] },
  ],
  total: { key: 'total', label: 'Total', cells: [{ measure: 'incidents', column: null, value: 11 }] },
};

const page: ReportRecordsPage = {
  source: 'incidents',
  columns: [{ key: 'status', label: 'Status' }],
  from: '2026-01-01',
  to: '2026-12-01',
  refreshing: false,
  items: [
    {
      recordType: 'Incident',
      recordId: 'i1',
      recordNumber: 1,
      number: '26-000001',
      date: '2026-11-02',
      values: ['Open'],
    },
  ],
  totalCount: 1,
  pageNumber: 1,
  pageSize: 50,
  notIncluded: [{ what: 'Address', reason: 'needs location.read' }],
  captions: [],
};

const savedReport = (over: Partial<SavedReport> = {}): SavedReport => ({
  id: 'r1',
  name: 'Open incidents by status',
  description: 'For the morning meeting',
  definition: {
    source: 'incidents',
    output: 'Table',
    rows: ['status'],
    columns: null,
    measures: ['incidents'],
    filters: [],
    rowFields: [],
    dateField: 'occurred',
    sortBy: null,
    sortDescending: false,
  },
  ownerUserId: 'me',
  isMine: true,
  sharing: 'Private',
  sharedUnitIds: [],
  lastChangedUtc: '2026-12-01T10:00:00',
  version: 'v1',
  mayChange: true,
  mayUnshareOrDelete: true,
  notIncluded: [],
  ...over,
});

let saved: SavedReport = savedReport();
let runFailure: unknown;
let readFailure: unknown;
let rowFailure: unknown;
const runs: { reference: BuilderReference; parameters: ReportParameters }[] = [];
const rowReads: { reference: BuilderReference; page: number }[] = [];
const cellReads: { reference: BuilderReference; parameters: ReportParameters; cell: ReportCellReference }[] = [];
const created: SaveReportRequest[] = [];
const updated: SaveReportRequest[] = [];
const shared: ShareRequest[] = [];
let updateFailure: unknown;
const deleted: [string, string][] = [];

// As the real queries: a run is sent once per Run, never again on focus or mount.
const runOnce = { staleTime: Infinity, refetchOnWindowFocus: false, refetchOnMount: false, retry: false } as const;
let updatedDefinition: SavedReport['definition'] | undefined;

vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  reportCatalogQuery: {
    queryKey: ['reports', 'catalog'],
    // The reader's catalog: a source whose reads they lack, or whose module is off, is not in it.
    queryFn: () =>
      Promise.resolve({ ...catalog, sources: catalog.sources.filter((s) => !hiddenSources.includes(s.key)) }),
  },
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  savedReportQuery: (id: string) => ({
    queryKey: ['reports', 'saved', id],
    queryFn: () => (readFailure ? Promise.reject(readFailure) : Promise.resolve(saved)),
    // As the real query, and fresh in the cache as an app's default stale time keeps it: the screen still reads anew.
    refetchOnMount: 'always' as const,
    staleTime: 60_000,
  }),
  codeGroupsQuery: {
    queryKey: ['reports', 'code-groups'],
    queryFn: () => Promise.resolve({ mine: [], sharedWithMe: [], others: [] }),
  },
  reportOfficersQuery: {
    queryKey: ['reports', 'officers'],
    queryFn: () => {
      officerReads++;
      return Promise.resolve([
        { key: 'name:n1', label: 'ANA RIVERA (77)' },
        { key: 'badge:4471', label: 'J. SMITH (4471)' },
      ]);
    },
    staleTime: Infinity,
  },
  reportInvestigatorsQuery: {
    queryKey: ['reports', 'investigators'],
    queryFn: () => {
      investigatorReads++;
      return Promise.resolve([{ key: 'u1', label: 'Det. Rivera' }]);
    },
    staleTime: Infinity,
  },
  // A saved filter's own values, named for a reader who runs it without building (GET /reports/officers?keys=): only
  // those the server knows, spelt as its filter matches them.
  reportOfficerNamesQuery: (keys: readonly string[]) => ({
    queryKey: ['reports', 'officers', 'named', keys],
    queryFn: () => {
      officerNameReads.push([...keys]);
      return Promise.resolve(
        [
          { key: 'name:n1', label: 'ANA RIVERA (77)' },
          { key: 'badge:4471', label: 'J. SMITH (4471)' },
        ].filter((o) => keys.includes(o.key)),
      );
    },
    staleTime: Infinity,
  }),
  reportInvestigatorNamesQuery: (keys: readonly string[]) => ({
    queryKey: ['reports', 'investigators', 'named', keys],
    queryFn: () => {
      investigatorNameReads.push([...keys]);
      return Promise.resolve(
        keys.some((k) => k.toLowerCase() === detective) ? [{ key: detective, label: 'Det. Rivera' }] : [],
      );
    },
    staleTime: Infinity,
  }),
  chargeLabelsQuery: (ids: readonly string[]) => ({
    queryKey: ['charges', 'labels', ids],
    queryFn: () => {
      chargeLabelReads.push([...ids]);
      return Promise.resolve(ids.includes('c1') ? { c1: 'THEFT (31.03)' } : {});
    },
    staleTime: Infinity,
  }),
  builderRunQuery: (reference: BuilderReference, parameters: ReportParameters) => ({
    queryKey: ['reports', 'builder-run', reference, parameters],
    queryFn: () => {
      runs.push({ reference, parameters });
      return runFailure ? Promise.reject(runFailure) : Promise.resolve(result);
    },
    ...runOnce,
  }),
  builderRowsQuery: (reference: BuilderReference, parameters: ReportParameters, p: number, size: number) => ({
    queryKey: ['reports', 'builder-rows', reference, parameters, p, size],
    queryFn: () => {
      rowReads.push({ reference, page: p });
      return rowFailure ? Promise.reject(rowFailure) : Promise.resolve(page);
    },
    ...runOnce,
  }),
  builderCellRowsQuery: (reference: BuilderReference, parameters: ReportParameters, cell: ReportCellReference) => ({
    queryKey: ['reports', 'builder-cell-rows', reference, parameters, cell],
    queryFn: () => {
      cellReads.push({ reference, parameters, cell });
      return Promise.resolve({
        measure: 'incidents',
        measureTitle: 'Incidents',
        unit: 'Incident',
        rowLabel: 'Open',
        columnLabel: null,
        period: 'Current',
        part: null,
        from: '2026-01-01',
        to: '2026-12-01',
        refreshing: false,
        items: [
          {
            recordType: 'Incident',
            recordId: 'i1',
            recordNumber: 1,
            number: '26-000001',
            date: '2026-11-02',
            detail: null,
            value: null,
            counted: 1,
          },
        ],
        totalCount: 1,
        pageNumber: 1,
        pageSize: 50,
      });
    },
    ...runOnce,
  }),
  createSavedReport: (body: SaveReportRequest) => {
    created.push(body);
    return Promise.resolve(savedReport({ id: 'r2', name: body.name }));
  },
  updateSavedReport: (_id: string, body: SaveReportRequest) => {
    updated.push(body);
    return updateFailure
      ? Promise.reject(updateFailure)
      : Promise.resolve(
          savedReport({ name: body.name, version: 'v2', definition: updatedDefinition ?? savedReport().definition }),
        );
  },
  deleteSavedReport: (id: string, version: string) => {
    deleted.push([id, version]);
    return Promise.resolve();
  },
  shareSavedReport: (_id: string, body: ShareRequest) => {
    shared.push(body);
    return Promise.resolve(savedReport({ sharing: body.sharing, version: 'v2' }));
  },
}));

const { BuilderScreen } = await import('./BuilderScreen');

function mount(
  props: { savedId?: string; fromId?: string } = {},
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } }),
) {
  return render(
    <QueryClientProvider client={client}>
      <BuilderScreen {...props} />
    </QueryClientProvider>,
  );
}

const choose = async (user: ReturnType<typeof userEvent.setup>, label: RegExp, option: string) => {
  await user.click(screen.getByRole('button', { name: label }));
  await user.click(await screen.findByRole('option', { name: option }));
};

beforeEach(() => {
  permissions = ['reports.run', 'reports.build'];
  saved = savedReport();
  routerState = {};
  runFailure = undefined;
  readFailure = undefined;
  page.totalCount = 1;
  rowFailure = undefined;
  updateFailure = undefined;
  updatedDefinition = undefined;
  for (const list of [
    runs,
    rowReads,
    cellReads,
    created,
    updated,
    shared,
    deleted,
    chargeLabelReads,
    officerNameReads,
    investigatorNameReads,
  ])
    list.length = 0;
  officerReads = 0;
  investigatorReads = 0;
  hiddenSources = [];
  navigate.mockClear();
});

it('runs a new definition only when Run is pressed, as a definition, and shows its figures', async () => {
  const user = userEvent.setup();
  const { container } = mount();
  await screen.findByRole('heading', { name: 'New custom report' });
  expect(runs).toHaveLength(0);
  await user.click(screen.getByRole('button', { name: 'Run' }));
  const table = await screen.findByRole('table', { name: 'New custom report' });
  expect(runs).toHaveLength(1);
  expect(runs[0]?.reference).toEqual({
    definition: expect.objectContaining({
      source: 'incidents',
      rows: ['status'],
      measures: ['incidents'],
      output: 'Table',
    }),
  });
  expect(runs[0]?.parameters).toEqual({ from: null, to: null, relative: 'YearToDate', comparison: 'None' });
  expect(within(table).getByRole('row', { name: /Open/ })).toBeInTheDocument();
  expect(screen.getByText(/11 records counted/)).toBeInTheDocument();
  // Changing the form runs nothing.
  await user.click(screen.getByRole('checkbox', { name: 'Incidents' }));
  expect(runs).toHaveLength(1);
  expect((await axe(container)).violations).toEqual([]);
});

it('says what is missing before anything is sent, and a refusal beside its section', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByRole('heading', { name: 'New custom report' });
  await user.click(screen.getByRole('checkbox', { name: 'Incidents' }));
  await user.click(screen.getByRole('button', { name: 'Run' }));
  expect(runs).toHaveLength(0);
  expect(screen.getAllByText('Choose at least one measure.').length).toBeGreaterThan(0);

  await user.click(screen.getByRole('checkbox', { name: 'Incidents' }));
  runFailure = new ApiProblem(400, {
    code: 'validation',
    title: 'Validation failed',
    errors: { 'Definition.Filters[0].Values': ['Not a value of zip code: abc.'] },
  });
  await user.click(screen.getByRole('button', { name: 'Run' }));
  const filters = await screen.findByRole('group', { name: 'Filters' });
  expect(await within(filters).findByText('Not a value of zip code: abc.')).toBeInTheDocument();
});

it("lists a figure's records under the report, over the dates the run resolved", async () => {
  const user = userEvent.setup();
  mount();
  await user.click(await screen.findByRole('button', { name: 'Run' }));
  const table = await screen.findByRole('table', { name: 'New custom report' });
  await user.click(within(within(table).getByRole('row', { name: /Open/ })).getByRole('button', { name: /6/ }));
  expect(await screen.findByRole('heading', { name: 'Incidents: Open' })).toBeInTheDocument();
  expect(cellReads[0]?.parameters).toMatchObject({ from: '2026-01-01', to: '2026-12-01', relative: null });
  expect(cellReads[0]?.cell).toMatchObject({ measure: 'incidents', row: 'Open', column: null, period: 'Current' });
  const grid = screen.getByRole('grid', { name: 'Incidents: Open' });
  expect(within(grid).getAllByRole('row')[1]).toHaveAttribute('data-href', '/app/incidents/i1');
});

it('runs a saved report as itself until it is changed, then runs the changes', async () => {
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('table');
  expect(runs[0]?.reference).toEqual({ savedReportId: 'r1' });
  await choose(user, /Rows$/, 'ZIP code');
  expect(screen.getByText('Runs your changes, which are not saved yet.')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await vi.waitFor(() => expect(runs).toHaveLength(2));
  expect(runs[1]?.reference).toEqual({ definition: expect.objectContaining({ rows: ['zip'] }) });
});

it('lets a sharee without reports.build read and run a report, and nothing more', async () => {
  permissions = ['reports.run'];
  saved = savedReport({
    isMine: false,
    ownerUserId: 'other',
    mayChange: false,
    mayUnshareOrDelete: false,
    sharing: 'Agency',
  });
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  expect(screen.getByRole('heading', { name: 'How this report counts' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Save/ })).toBeNull();
  expect(screen.queryByRole('button', { name: /Share/ })).toBeNull();
  expect(screen.queryByRole('button', { name: /Delete/ })).toBeNull();
  expect(screen.getByText(/Another user · Shared with the agency/)).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('table');
  expect(runs[0]?.reference).toEqual({ savedReportId: 'r1' });
});

it('neither edits nor copies a definition whose values are withheld, and names what is withheld', async () => {
  saved = savedReport({
    isMine: false,
    mayChange: false,
    mayUnshareOrDelete: true,
    sharing: 'Agency',
    notIncluded: [{ what: 'The values of the filter "Investigator"', reason: 'needs reports.officer' }],
    definition: { ...savedReport().definition, filters: [{ field: 'investigator', values: [] }] },
  });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  expect(screen.getByText('The values of the filter "Investigator": needs reports.officer')).toBeInTheDocument();
  expect(screen.getByText(/Investigator: values not shown to you/)).toBeInTheDocument();
  // Without reports.officer the lists are never asked for: each read would be refused, and audited as refused.
  expect(investigatorReads + officerReads).toBe(0);
  expect(screen.queryByRole('button', { name: 'Save as' })).toBeNull();
  // An administrator may make it private or delete it.
  expect(screen.getByRole('button', { name: 'Make private' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Delete' })).toBeInTheDocument();
});

it('saves a new report by name and opens it with a notice', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByRole('heading', { name: 'New custom report' });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save the report' });
  expect(within(dialog).getByText(/Do not name a person/)).toBeInTheDocument();
  await user.type(within(dialog).getByRole('textbox', { name: /Name/ }), 'By status');
  await user.click(within(dialog).getByRole('button', { name: 'Save new report' }));
  await vi.waitFor(() => expect(created).toHaveLength(1));
  expect(created[0]).toMatchObject({ name: 'By status', definition: { source: 'incidents', rows: ['status'] } });
  expect(navigate).toHaveBeenCalledWith(
    expect.objectContaining({
      to: '/reports/saved/$id',
      params: { id: 'r2' },
      state: { reportNotice: expect.stringMatching(/private until you share it/) },
    }),
  );
});

it('saves with the version the edit began from, and keeps the edits when someone saved meanwhile', async () => {
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  await choose(user, /Rows$/, 'ZIP code');
  updateFailure = new ApiProblem(409, { code: 'concurrency', title: 'Conflict', detail: 'Saved meanwhile.' });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save the report' });
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await vi.waitFor(() => expect(updated).toHaveLength(1));
  expect(updated[0]).toMatchObject({ expectedVersion: 'v1', definition: { rows: ['zip'] } });
  expect(await screen.findByRole('button', { name: 'Show the newest version' })).toBeInTheDocument();
  expect(screen.getByText('Runs your changes, which are not saved yet.')).toBeInTheDocument();
});

it('shares with the agency, sending the version it read', async () => {
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  await user.click(screen.getByRole('button', { name: 'Share' }));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: /Who may run it$/ }));
  await user.click(await screen.findByRole('option', { name: /With the agency/ }));
  await user.click(within(dialog).getByRole('button', { name: 'Save sharing' }));
  await vi.waitFor(() => expect(shared).toHaveLength(1));
  expect(shared[0]).toEqual({ sharing: 'Agency', unitIds: null, expectedVersion: 'v1' });
  expect(await screen.findByText('The sharing is saved.')).toBeInTheDocument();
});

it('lists the records of a list a page at a time, and prints it only for records.export', async () => {
  const user = userEvent.setup();
  permissions = ['reports.run', 'reports.build', 'records.print'];
  mount();
  await screen.findByRole('heading', { name: 'New custom report' });
  await choose(user, /Show as$/, 'List of records');
  expect(screen.queryByRole('button', { name: /Compare with$/ })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Run' }));
  const grid = await screen.findByRole('grid', { name: 'New custom report' });
  expect(within(grid).getByText('Incident 26-000001')).toBeInTheDocument();
  expect(within(grid).getAllByRole('row')[1]).toHaveAttribute('data-href', '/app/incidents/i1');
  expect(rowReads[0]?.reference).toEqual({
    definition: expect.objectContaining({ output: 'Rows', rowFields: ['status', 'zip'] }),
  });
  expect(screen.getByText('Address: needs location.read')).toBeInTheDocument();
  // A list is records in bulk: its PDF and CSV need records.export (D32).
  expect(screen.queryByRole('button', { name: /Print/ })).toBeNull();
  expect(screen.queryByRole('button', { name: /Export/ })).toBeNull();
});

it("offers a list's PDF and CSV to records.export, and a table's PDF to records.print", async () => {
  const user = userEvent.setup();
  permissions = ['reports.run', 'reports.build', 'records.export'];
  const { unmount } = mount();
  await screen.findByRole('heading', { name: 'New custom report' });
  await choose(user, /Show as$/, 'List of records');
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('grid', { name: 'New custom report' });
  expect(screen.getByRole('button', { name: 'Print the list' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
  unmount();

  permissions = ['reports.run', 'reports.build', 'records.print'];
  mount();
  await user.click(await screen.findByRole('button', { name: 'Run' }));
  await screen.findByRole('table', { name: 'New custom report' });
  expect(screen.getByRole('button', { name: 'Print' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Export to CSV' })).toBeNull();
});

it('runs again on Run with nothing changed, and a 400 on a list puts its message beside its section', async () => {
  const user = userEvent.setup();
  mount();
  await user.click(await screen.findByRole('button', { name: 'Run' }));
  await screen.findByRole('table', { name: 'New custom report' });
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await vi.waitFor(() => expect(runs).toHaveLength(2));
  expect(runs[1]).toEqual(runs[0]);

  await choose(user, /Show as$/, 'List of records');
  rowFailure = new ApiProblem(400, {
    code: 'validation',
    title: 'Validation failed',
    errors: { 'Report.Definition.Filters[0].Values': ['Not a value of zip code: 123.'] },
  });
  await user.click(screen.getByRole('button', { name: 'Run' }));
  const filters = await screen.findByRole('group', { name: 'Filters' });
  expect(await within(filters).findByText('Not a value of zip code: 123.')).toBeInTheDocument();
});

it('after a save, Run runs the saved report as it now is', async () => {
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('table');
  await choose(user, /Show as$/, 'List of records');
  updatedDefinition = {
    ...savedReport().definition,
    output: 'Rows',
    rows: [],
    measures: [],
    rowFields: ['status', 'zip'],
  };
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save the report' });
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await screen.findByText('Saved.');
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('grid', { name: 'Open incidents by status' });
  expect(rowReads.at(-1)?.reference).toEqual({ savedReportId: 'r1' });
  // The table of the run before the save is gone, and no run of figures was sent for the list.
  expect(screen.queryByRole('table')).toBeNull();
  expect(runs).toHaveLength(1);
});

it('neither edits nor copies a report whose fields the reader may not build with', async () => {
  saved = savedReport({
    isMine: false,
    mayChange: false,
    mayUnshareOrDelete: false,
    sharing: 'Agency',
    definition: { ...savedReport().definition, rows: ['officer'] },
  });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  expect(screen.getByText(/It uses a field you may not build with \(officer\)/)).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'How this report counts' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Save as' })).toBeNull();
  expect(screen.queryByRole('button', { name: /Share/ })).toBeNull();
});

it('offers an owner who lost a permission no share, only to make it private', async () => {
  saved = savedReport({ mayChange: false, sharing: 'Agency' });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  expect(screen.getByText('You cannot change this report now')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Share' })).toBeNull();
  expect(screen.getByRole('button', { name: 'Make private' })).toBeInTheDocument();
});

it('says a report just saved once', async () => {
  routerState = { reportNotice: 'Saved as "By status". It is private until you share it.' };
  mount({ savedId: 'r1' });
  expect(await screen.findByText('Saved as "By status". It is private until you share it.')).toBeInTheDocument();
  expect(navigate).toHaveBeenCalledWith(expect.objectContaining({ state: {}, replace: true }));
});

it('deletes on confirmation with the version it read, and leaves for the catalog with a notice', async () => {
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  await user.click(screen.getByRole('button', { name: 'Delete' }));
  const dialog = await screen.findByRole('alertdialog', { name: 'Delete this report?' });
  await user.click(within(dialog).getByRole('button', { name: 'Delete the report' }));
  await vi.waitFor(() => expect(deleted).toEqual([['r1', 'v1']]));
  expect(navigate).toHaveBeenCalledWith({
    to: '/reports',
    state: { reportNotice: '"Open incidents by status" was deleted.' },
  });
});

it('says a report deleted since an earlier visit is not found, never its cached copy', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const first = mount({ savedId: 'r1' }, client);
  await screen.findByRole('heading', { name: 'Open incidents by status' });
  first.unmount();
  readFailure = new ApiProblem(404, { code: 'not-found', detail: 'Saved report not found.' });
  mount({ savedId: 'r1' }, client);
  expect(await screen.findByRole('heading', { name: 'Report not found' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Run' })).toBeNull();
});

it('tells a reader shown the definition in words why the server refused a run', async () => {
  permissions = ['reports.run'];
  saved = savedReport({ isMine: false, mayChange: false, mayUnshareOrDelete: false, sharing: 'Agency' });
  runFailure = new ApiProblem(400, {
    code: 'validation',
    title: 'Validation failed',
    errors: { 'Definition.Filters[0].Values': ['A code group this report uses no longer exists.'] },
  });
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'How this report counts' });
  await user.click(screen.getByRole('button', { name: 'Run' }));
  expect(await screen.findByText('A code group this report uses no longer exists.')).toBeInTheDocument();
});

it('starts a list again at its first page on Run', async () => {
  page.totalCount = 120;
  const user = userEvent.setup();
  mount();
  await screen.findByRole('heading', { name: 'New custom report' });
  await choose(user, /Show as$/, 'List of records');
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('grid', { name: 'New custom report' });
  await user.click(screen.getByRole('button', { name: 'Next page' }));
  await vi.waitFor(() => expect(rowReads.at(-1)?.page).toBe(2));
  await user.click(screen.getByRole('button', { name: 'Run' }));
  await vi.waitFor(() => expect(rowReads.at(-1)?.page).toBe(1));
  // Only the first page was read again, never the page the user had left.
  expect(rowReads.map((r) => r.page)).toEqual([1, 2, 1]);
});

it('chooses officers from those on the records the reader may open, keeping a saved one the list no longer holds', async () => {
  permissions = ['reports.run', 'reports.build', 'reports.officer', 'charge.read'];
  saved = byOfficer();
  const user = userEvent.setup();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Violations by officer' });
  const officers = await screen.findByRole('group', { name: 'Officer on the citation (D16): values' });
  expect(within(officers).getByRole('checkbox', { name: 'ANA RIVERA (77)' })).toBeChecked();
  expect(within(officers).getByRole('checkbox', { name: 'J. SMITH (4471)' })).not.toBeChecked();
  // An officer saved earlier whom the list no longer holds stays chosen, in words, never as a key.
  expect(within(officers).getByRole('checkbox', { name: 'An officer chosen earlier' })).toBeChecked();
  expect(within(officers).getByRole('checkbox', { name: 'Not recorded' })).not.toBeChecked();
  expect(screen.queryByText(/badge:GONE|name:n1/)).toBeNull();
  // The saved charge is named by its id, not "A charge chosen earlier".
  expect(await screen.findByText('THEFT (31.03)')).toBeInTheDocument();
  expect(screen.queryByText('A charge chosen earlier')).toBeNull();
  expect(chargeLabelReads).toEqual([['c1']]);

  await user.click(within(officers).getByRole('checkbox', { name: 'J. SMITH (4471)' }));
  await user.click(within(officers).getByRole('checkbox', { name: 'An officer chosen earlier' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save the report' });
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await vi.waitFor(() => expect(updated).toHaveLength(1));
  expect(updated[0]?.definition.filters).toEqual([
    { field: 'officer', values: ['name:n1', 'badge:4471'] },
    { field: 'charge', values: ['c1'] },
  ]);
  expect(officerReads).toBe(1);
  // The investigators are another list, read only for an investigator filter.
  expect(investigatorReads).toBe(0);
});

it('reads the officers only once a filter on them is shown', async () => {
  permissions = ['reports.run', 'reports.build', 'reports.officer'];
  saved = byOfficer({ definition: { ...byOfficer().definition, filters: [] } });
  const user = userEvent.setup();
  const { container } = mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Violations by officer' });
  await choose(user, /Add a filter on/, 'Officer on the citation (D16)');
  expect(officerReads).toBe(0);
  await user.click(screen.getByRole('button', { name: 'Add filter' }));
  expect(await screen.findByRole('checkbox', { name: 'J. SMITH (4471)' })).toBeInTheDocument();
  expect(officerReads).toBe(1);
  expect((await axe(container)).violations).toEqual([]);
});

it('names the charges of a report shown in words, and counts its officers for a reader the server would not name them to', async () => {
  // reports.officer without reports.build or citation.read: the whole list is the builder's, and the server names a
  // filter's officers only to a reader of the citations, so neither is asked for.
  permissions = ['reports.run', 'reports.officer', 'charge.read'];
  saved = byOfficer({ isMine: false, ownerUserId: 'other', mayChange: false, mayUnshareOrDelete: false });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Violations by officer' });
  // The reader cannot have the officers named: they are counted, never shown as keys.
  expect(await screen.findByText('Charge: THEFT (31.03)')).toBeInTheDocument();
  expect(screen.getByText('Officer on the citation (D16): 2 more values')).toBeInTheDocument();
  expect([officerReads, officerNameReads.length]).toEqual([0, 0]);
});

it("names a shared report's officers to a sharee who holds reports.officer, reading only the filter's own values", async () => {
  // The owner's ruling of 6 December 2026 on #496: a sharee without reports.build sees the officers' names. Their
  // catalog holds no builder source (the server's, for a reader without reports.build), so the field is not in it.
  permissions = ['reports.run', 'reports.officer', 'citation.read', 'charge.read'];
  hiddenSources = catalog.sources.map((s) => s.key);
  saved = byOfficer({
    isMine: false,
    ownerUserId: 'other',
    mayChange: false,
    mayUnshareOrDelete: false,
    definition: {
      ...byOfficer().definition,
      filters: [
        { field: 'officer', values: ['name:n1', 'badge:GONE', 'none'] },
        { field: 'charge', values: ['c1'] },
      ],
    },
  });
  const { container } = mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Violations by officer' });
  // The named officer, the filter's "none", and a value the server does not name counted, never shown as a key.
  expect(await screen.findByText('Officer: ANA RIVERA (77), Not recorded, 1 more value')).toBeInTheDocument();
  expect(screen.queryByText(/GONE|name:/)).toBeNull();
  // Only the filter's own values are asked about, once each; the whole list is never read.
  expect(officerNameReads).toEqual([['badge:GONE', 'name:n1']]);
  expect([officerReads, investigatorReads, investigatorNameReads.length]).toEqual([0, 0, 0]);
  expect((await axe(container)).violations).toEqual([]);
});

it("names a shared report's investigators to a sharee who holds reports.officer and the cases' reads", async () => {
  permissions = ['reports.run', 'reports.officer', 'incident.read', 'case.read'];
  hiddenSources = catalog.sources.map((s) => s.key);
  saved = savedReport({
    name: 'Cases by investigator',
    isMine: false,
    ownerUserId: 'other',
    mayChange: false,
    mayUnshareOrDelete: false,
    definition: {
      source: 'cases',
      output: 'Table',
      rows: [],
      columns: null,
      measures: ['cases'],
      filters: [{ field: 'investigator', values: [detective.toUpperCase()] }],
      rowFields: [],
      dateField: 'opened',
      sortBy: null,
      sortDescending: false,
    },
  });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Cases by investigator' });
  // A saved id in capitals is the investigator the server names.
  expect(await screen.findByText('Investigator: Det. Rivera')).toBeInTheDocument();
  expect(investigatorNameReads).toEqual([[detective.toUpperCase()]]);
  expect([officerReads, investigatorReads, officerNameReads.length]).toEqual([0, 0, 0]);
});

it("asks no names of a sharee without the investigators' source reads", async () => {
  permissions = ['reports.run', 'reports.officer', 'case.read'];
  saved = savedReport({
    name: 'Cases by investigator',
    isMine: false,
    ownerUserId: 'other',
    mayChange: false,
    mayUnshareOrDelete: false,
    definition: {
      ...savedReport().definition,
      source: 'cases',
      measures: ['cases'],
      filters: [{ field: 'investigator', values: [detective.toUpperCase()] }],
      dateField: 'opened',
    },
  });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Cases by investigator' });
  expect(await screen.findByText('Investigator: 1 more value')).toBeInTheDocument();
  expect(investigatorNameReads.length + investigatorReads).toBe(0);
});

it('names the officers of a definition shown in words for a holder who may list them', async () => {
  permissions = ['reports.run', 'reports.build', 'reports.officer', 'charge.read', 'citation.read'];
  // A field this reader's catalog no longer has: the definition is shown in words, not edited.
  saved = byOfficer({ definition: { ...byOfficer().definition, rows: ['retired-field'] } });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Violations by officer' });
  expect(await screen.findByText('Officer on the citation (D16): ANA RIVERA (77), 1 more value')).toBeInTheDocument();
  expect(screen.getByText('Charge: THEFT (31.03)')).toBeInTheDocument();
  expect(officerReads).toBe(1);
  // A builder reads the whole list only, never the filter's values as well (each read is an audit row).
  expect(officerNameReads).toHaveLength(0);
});

it("asks for no list whose field is not in the reader's catalog, since the server would refuse it", async () => {
  permissions = ['reports.run', 'reports.build', 'reports.officer'];
  // Without citation.read (or with the citations module off) the violations source is not theirs.
  hiddenSources = ['violations'];
  saved = byOfficer();
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Violations by officer' });
  expect(await screen.findByRole('heading', { name: 'How this report counts' })).toBeInTheDocument();
  expect(officerReads + investigatorReads).toBe(0);
});

it('chooses investigators from those of the cases the reader may open', async () => {
  permissions = ['reports.run', 'reports.build', 'reports.officer', 'incident.read', 'case.read'];
  saved = savedReport({
    name: 'Cases by investigator',
    definition: {
      source: 'cases',
      output: 'Table',
      rows: [],
      columns: null,
      measures: ['cases'],
      filters: [{ field: 'investigator', values: ['U1'] }],
      rowFields: [],
      dateField: 'opened',
      sortBy: null,
      sortDescending: false,
    },
  });
  mount({ savedId: 'r1' });
  await screen.findByRole('heading', { name: 'Cases by investigator' });
  const group = await screen.findByRole('group', { name: 'Investigator: values' });
  // A saved id in capitals is the listed investigator, not one chosen earlier.
  expect(within(group).getByRole('checkbox', { name: 'Det. Rivera' })).toBeChecked();
  expect(within(group).getByRole('checkbox', { name: 'No investigator assigned' })).not.toBeChecked();
  expect(within(group).queryByRole('checkbox', { name: /chosen earlier/ })).toBeNull();
  expect([officerReads, investigatorReads]).toEqual([0, 1]);
  expect(officerNameReads.length + investigatorNameReads.length).toBe(0);
});
