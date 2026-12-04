// The builder with the router and the API replaced: nothing runs until Run; a new definition runs as a definition, a
// saved report as itself until it is changed; what is missing is said before anything is sent, and a 400 beside its
// section; a figure lists its records under the report; Save, Save as, Share and Delete only where the server would take
// them (mayChange, mayUnshareOrDelete, reports.build); a definition with withheld values is shown, never edited or
// copied; a stale save keeps the edits and offers the newest version.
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
  ],
};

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
  reportCatalogQuery: { queryKey: ['reports', 'catalog'], queryFn: () => Promise.resolve(catalog) },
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
  for (const list of [runs, rowReads, cellReads, created, updated, shared, deleted]) list.length = 0;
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
