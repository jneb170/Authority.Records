// The NIBRS work queue with the router and the API replaced: each row's record, status, report, change and times; the
// links to each record's NIBRS section (the React incident's, arrest's and citation's); the tabs and the request each sends; the empty queue of each tab; and a
// refusal (roles change mid-session) shown as the server words it; the re-check button (roadmap 1.10N), its outcome and
// the queue read again after it.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { NibrsQueueItem, NibrsQueueParams, NibrsSubmittedQueueItem, NibrsSubmittedQueueParams } from './api';
import type { NibrsQueueView } from './listSearch';

type Nav = { search: (prev: object) => Record<string, unknown> };
const navigate = vi.fn<(nav: Nav) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
}));
let settingsError: unknown = null;
vi.mock('../../api/agency', () => ({
  useAgencySettings: () =>
    settingsError
      ? { data: undefined, error: settingsError }
      : { data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null },
}));

let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

let rows: NibrsQueueItem[] = [];
let total: number | undefined;
let failure: unknown;
const asked: NibrsQueueParams[] = [];
let submittedRows: NibrsSubmittedQueueItem[] = [];
const askedSubmitted: NibrsSubmittedQueueParams[] = [];
const recheck = vi.fn<() => Promise<unknown>>();
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  recheckNibrsReports: () => recheck(),
  nibrsSubmittedQueueQuery: (params: NibrsSubmittedQueueParams) => ({
    queryKey: ['nibrs', 'queue-submitted', params],
    queryFn: () => {
      askedSubmitted.push(params);
      return Promise.resolve({
        items: submittedRows,
        pageNumber: params.page,
        pageSize: params.size,
        totalCount: submittedRows.length,
      });
    },
  }),
  nibrsQueueQuery: (params: NibrsQueueParams) => ({
    queryKey: ['nibrs', 'queue', params],
    queryFn: () => {
      asked.push(params);
      if (failure) return Promise.reject(failure);
      return Promise.resolve({
        items: rows,
        pageNumber: params.page,
        pageSize: params.size,
        totalCount: total ?? rows.length,
      });
    },
  }),
}));

const { NibrsQueueScreen } = await import('./NibrsQueueScreen');

function mount(view: Partial<NibrsQueueView> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NibrsQueueScreen view={{ tab: 'all', page: 1, size: 50, ...view }} />
    </QueryClientProvider>,
  );
}

const item = (over: Partial<NibrsQueueItem> = {}): NibrsQueueItem => ({
  reportId: 'r-1',
  sourceKind: 'Incident',
  sourceId: '11111111-1111-1111-1111-111111111111',
  sourceRecordNumber: 10007,
  reportType: 'GroupAIncident',
  status: 'ChangedSinceAcceptance',
  acceptedNumber: '26-004512',
  acceptedOn: '2026-11-26',
  changedAtUtc: '2026-11-28T15:00:00',
  changeSummary: 'Changed since the state accepted it: Offense.',
  recordsCheckState: null,
  recordsSentBackAtUtc: null,
  ...over,
});

/** A tab's accessible name without spaces: jsdom leaves out the space between the tab's flex items. */
const tabName = (expected: string) => (name: string) => name.replace(/\s+/g, '') === expected.replace(/\s+/g, '');

beforeEach(() => {
  navigate.mockClear();
  asked.length = 0;
  askedSubmitted.length = 0;
  submittedRows = [];
  rows = [];
  total = undefined;
  permissions = ['nibrs.report', 'incident.read', 'arrest.read', 'citation.read'];
  failure = undefined;
  settingsError = null;
  recheck.mockReset();
});

describe('the NIBRS work queue', () => {
  it('lists each report with its record, status, report, change and times, and passes axe', async () => {
    rows = [
      item(),
      item({
        reportId: 'r-2',
        sourceRecordNumber: 10011,
        acceptedNumber: '26-004421',
        status: 'DeletionNeeded',
        changeSummary: 'The incident reports no Group A offense now.',
        acceptedOn: '2026-11-22',
        changedAtUtc: '2026-11-27T20:30:00',
      }),
    ];
    const { container } = mount();
    const table = await screen.findByRole('grid', { name: 'NIBRS work queue: All' });
    await within(table).findByText('Incident #10011');
    const [, first, second] = within(table).getAllByRole('row');
    if (!first || !second) throw new Error('Expected two rows.');

    expect(within(first).getByRole('rowheader')).toHaveTextContent('Incident #10007');
    expect(within(first).getByText('Changed since acceptance')).toBeInTheDocument();
    expect(within(first).getByText('Resubmit')).toBeInTheDocument();
    expect(within(first).getByText('Group A incident')).toBeInTheDocument();
    // The number the state accepted it under, named for a screen reader.
    expect(within(first).getByText('26-004512')).toBeInTheDocument();
    expect(within(first).getByText('Incident number (DE 2):', { exact: false })).toBeInTheDocument();
    expect(within(first).getByText('Changed since the state accepted it: Offense.')).toBeInTheDocument();
    expect(within(first).getByText('Nov 26, 2026')).toBeInTheDocument();
    // In the agency's zone and clock: 15:00 UTC is 09:00 in Chicago in November.
    expect(within(first).getByText(/Nov 28, 2026.*09:00.*CST/)).toBeInTheDocument();

    expect(within(second).getByText('Deletion needed')).toBeInTheDocument();
    expect(within(second).getByText('Ask the state to delete')).toBeInTheDocument();
    expect(within(second).getByText('The incident reports no Group A offense now.')).toBeInTheDocument();
    expect(within(second).getByText(/Nov 27, 2026.*14:30.*CST/)).toBeInTheDocument();

    expect(screen.getByText('2 reports to resubmit or delete')).toBeInTheDocument();
    expect(asked.at(-1)).toEqual({ status: undefined, page: 1, size: 50 });
    expect((await axe(container)).violations).toEqual([]);
  });

  it("makes each row one link to its record's NIBRS section: the React incident's, arrest's or citation's", async () => {
    rows = [
      item(),
      item({
        reportId: 'r-2',
        sourceKind: 'Arrest',
        sourceId: '22222222-2222-4222-8222-222222222222',
        sourceRecordNumber: 20003,
        reportType: 'GroupBArrest',
        acceptedNumber: '20003',
      }),
      item({
        reportId: 'r-3',
        sourceKind: 'Citation',
        sourceId: '33333333-3333-4333-8333-333333333333',
        sourceRecordNumber: 30005,
        reportType: 'GroupBArrest',
        acceptedNumber: '30005',
      }),
    ];
    mount();
    const open = (name: string) => screen.findByRole('row', { name });
    expect(await open('Incident #10007, opens its NIBRS section')).toHaveAttribute(
      'data-href',
      '/app/incidents/11111111-1111-1111-1111-111111111111#sec-nibrs',
    );
    // The React arrest shows its report since classic B11.
    expect(await open('Arrest #20003, opens its NIBRS section')).toHaveAttribute(
      'data-href',
      '/app/arrests/22222222-2222-4222-8222-222222222222#sec-nibrs',
    );
    expect(await open('Citation #30005, opens its NIBRS section')).toHaveAttribute(
      'data-href',
      '/app/citations/33333333-3333-4333-8333-333333333333#sec-nibrs',
    );
    // One link per row, not a second one inside it: one tab stop.
    expect(screen.queryAllByRole('link')).toHaveLength(0);
    expect(screen.getAllByText('Group B arrest')).toHaveLength(2);
    expect(screen.getAllByText('Arrest transaction number (DE 41):', { exact: false })).toHaveLength(2);
  });

  it('carries Records’ plain mark on a report not yet checked or sent back, and nothing otherwise', async () => {
    rows = [
      item({ recordsCheckState: 'Due' }),
      item({ reportId: 'r-2', sourceRecordNumber: 10011, recordsCheckState: 'WithOfficer', recordsSentBackAtUtc: '2027-01-03T18:00:00Z' }),
      item({ reportId: 'r-3', sourceRecordNumber: 10012 }),
    ];
    mount();
    expect(await screen.findByText('Not yet checked by Records')).toBeInTheDocument();
    expect(screen.getByText('Sent back Jan 3, 2027, with the officer')).toBeInTheDocument();
    expect(screen.getAllByText(/Records|with the officer/)).toHaveLength(2);
  });

  it('shows a dash for a change the server leaves out', async () => {
    rows = [item({ changeSummary: null, changedAtUtc: null })];
    mount();
    const table = await screen.findByRole('grid', { name: 'NIBRS work queue: All' });
    await within(table).findByText('Incident #10007');
    expect(within(table).getAllByText('—')).toHaveLength(2);
  });

  it('asks for the tab it opens on, and puts a new tab in the URL from its first page on Enter', async () => {
    mount({ tab: 'delete', page: 3 });
    expect(await screen.findByRole('tab', { name: tabName('To delete'), selected: true })).toBeInTheDocument();
    expect(asked.at(-1)).toEqual({ status: 'DeletionNeeded', page: 3, size: 50 });

    screen.getByRole('tab', { name: tabName('To delete') }).focus();
    await userEvent.keyboard('{ArrowLeft}');
    expect(navigate).not.toHaveBeenCalled();
    await userEvent.keyboard('{Enter}');
    const nav = navigate.mock.calls.at(-1)?.[0];
    expect(nav?.search({ queue: 'delete', page: 3, size: 100 })).toEqual({
      queue: 'resubmit',
      page: undefined,
      size: 100,
    });

    screen.getByRole('tab', { name: tabName('To resubmit') }).focus();
    await userEvent.keyboard('{ArrowLeft}{Enter}');
    expect(navigate.mock.calls.at(-1)?.[0].search({ queue: 'delete', page: 3 })).toEqual({
      queue: undefined,
      page: undefined,
      size: undefined,
    });
  });

  it.each([
    ['awaiting', 'AwaitingResponse'],
    ['rejected', 'Rejected'],
    ['rejectedAfter', 'RejectedAfterAcceptance'],
  ] as const)(
    'asks for the %s kind of submitted report on its tab, and not for the accepted reports',
    async (tab, kind) => {
      mount({ tab });
      await screen.findByText(/^No reports /);
      expect(askedSubmitted.at(-1)).toEqual({ kind, page: 1, size: 50 });
      expect(asked).toEqual([]);
    },
  );

  it('lists a submitted report with its record, outcome, submission and the state’s numbers, and passes axe', async () => {
    submittedRows = [
      {
        kind: 'Rejected',
        reportingYear: 2026,
        reportingMonth: 10,
        sequence: 2,
        sentOn: '2026-11-03',
        item: {
          submissionId: 'sub-1',
          itemId: 'item-1',
          sourceKind: 'Incident',
          sourceId: '11111111-1111-4111-8111-111111111111',
          sourceRecordNumber: 10007,
          reportType: 'GroupAIncident',
          action: 'Report',
          held: false,
          holdReasons: [],
          heldRules: [],
          heldRulesNotShown: 0,
          reportNumber: '26-004512',
          deleteNumber: null,
          deleteLine: null,
          firstLine: 2,
          lastLine: 5,
          outcome: 'Rejected',
          outcomeAtUtc: '2026-11-05T15:00:00',
          outcomeSource: 'Response',
          rejectedAfterAcceptance: false,
          rejectedUnchanged: false,
          deletedAtState: false,
          results: [
            {
              kind: 'Error',
              number: '404',
              segmentLevel: '4',
              dataElement: '13',
              message: 'the value is not valid',
              valueInError: 'XX',
              recordedByHand: false,
              responseLine: 3,
              submissionRecordNumber: null,
            },
          ],
          resultsWithheld: ['Results about an arrestee are withheld from you.'],
        },
      },
    ];
    const { container } = mount({ tab: 'rejected' });
    expect(await screen.findByText('Incident #10007')).toBeInTheDocument();
    expect(screen.getByText('Group A incident')).toBeInTheDocument();
    expect(within(screen.getByRole('grid')).getByText('Rejected')).toBeInTheDocument();
    expect(screen.getByText(/^#2, sent /)).toBeInTheDocument();
    expect(screen.getByText('Error 404, Level 4, DE 13')).toBeInTheDocument();
    expect(screen.getByText(/the value is not valid/)).toBeInTheDocument();
    expect(screen.getByText('Results about an arrestee are withheld from you.')).toBeInTheDocument();
    expect(screen.getByRole('row', { name: /Incident #10007/ })).toHaveAttribute(
      'data-href',
      '/app/nibrs/submissions/sub-1',
    );
    expect(screen.getByText('1 report rejected by the state')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks for reports to resubmit on its tab', async () => {
    mount({ tab: 'resubmit' });
    expect(await screen.findByRole('tab', { name: tabName('To resubmit'), selected: true })).toBeInTheDocument();
    expect(asked.at(-1)).toEqual({ status: 'ChangedSinceAcceptance', page: 1, size: 50 });
  });

  it.each([
    [
      'all',
      'Nothing to resubmit or delete: every report the state accepted still matches its record.',
      'No reports to resubmit or delete',
    ],
    ['resubmit', 'No accepted report has changed since the state accepted it.', 'No reports to resubmit'],
    ['delete', 'No accepted report needs deleting at the state.', 'No reports to delete'],
    ['awaiting', 'No report sent to the state is waiting for its answer.', 'No reports awaiting the state'],
    ['rejected', 'No report the state rejected is waiting to be corrected.', 'No reports rejected by the state'],
    [
      'rejectedAfter',
      'The state has passed on no error about a report it accepted.',
      'No reports rejected after acceptance',
    ],
  ] as const)('says the %s tab is empty', async (tab, text, meta) => {
    mount({ tab });
    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(screen.getByText(meta)).toBeInTheDocument();
  });

  // The server reads a page past the end as the last page (ListPaging.ReadPageAsync), so an empty page with reports
  // left happens only when reports leave the queue between its count and its read; it must not say the queue is empty.
  it('says an empty page is empty, not the queue, while the count says reports remain', async () => {
    total = 3;
    mount({ page: 4 });
    expect(await screen.findByText('No reports on this page.')).toBeInTheDocument();
    expect(screen.getByText('3 reports to resubmit or delete')).toBeInTheDocument();
  });

  it.each([
    ['all', 'Nothing to resubmit or delete among the records you may open.'],
    ['resubmit', 'No report of a record you may open has changed since the state accepted it.'],
    ['delete', 'No report of a record you may open needs deleting at the state.'],
  ] as const)('says the %s tab is empty only of what a reader without arrest.read may open', async (tab, text) => {
    permissions = ['nibrs.report', 'incident.read', 'citation.read'];
    mount({ tab });
    expect(await screen.findByText(text)).toBeInTheDocument();
  });

  it('pages within its tab, and starts again from the first page at a new page size', async () => {
    rows = [item()];
    total = 120;
    mount({ tab: 'delete', page: 1 });
    await screen.findByText('Incident #10007');
    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(navigate.mock.calls.at(-1)?.[0].search({ queue: 'delete', page: 1, size: 50 })).toEqual({
      queue: 'delete',
      page: 2,
      size: 50,
    });

    await userEvent.click(screen.getByRole('button', { name: /Rows per page/ }));
    await userEvent.click(await screen.findByRole('option', { name: '100' }));
    expect(navigate.mock.calls.at(-1)?.[0].search({ queue: 'delete', page: 2, size: 50 })).toEqual({
      queue: 'delete',
      page: undefined,
      size: 100,
    });
  });

  it('shows a refusal as the server words it, and no table', async () => {
    failure = new ApiProblem(403, {
      title: 'Forbidden',
      status: 403,
      code: 'forbidden',
      detail: 'You do not have permission to do that.',
    });
    mount();
    expect(await screen.findByText('You do not have permission to do that.', { exact: false })).toBeInTheDocument();
    expect(screen.queryByRole('grid')).not.toBeInTheDocument();
  });

  it("never guesses a zone: without the agency's settings it says so and shows no time", async () => {
    settingsError = new ApiProblem(503, { title: 'Service unavailable', status: 503 });
    rows = [item()];
    mount();
    const table = await screen.findByRole('grid', { name: 'NIBRS work queue: All' });
    await within(table).findByText('Incident #10007');
    expect(screen.getByText("Could not load your agency's settings", { exact: false })).toBeInTheDocument();
    expect(within(table).getByText('…')).toBeInTheDocument();
    expect(within(table).queryByText(/CST/)).not.toBeInTheDocument();
  });

  it('checks the accepted reports again, says what it found, and reads the queue again', async () => {
    rows = [item()];
    recheck.mockResolvedValue({ checked: 12, changed: 2, failed: 0 });
    mount();
    await screen.findByText('Incident #10007');
    const before = asked.length;
    await userEvent.click(screen.getByRole('button', { name: 'Check accepted reports again' }));
    expect(recheck).toHaveBeenCalledTimes(1);
    const said = await screen.findByText('12 accepted reports checked, 2 changed.');
    expect(said.closest('[tabindex="-1"]')).toHaveFocus();
    await waitFor(() => expect(asked.length).toBeGreaterThan(before));
  });

  it('names the reports the re-check could not rebuild as failures', async () => {
    recheck.mockResolvedValue({ checked: 1, changed: 0, failed: 1 });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Check accepted reports again' }));
    expect(
      await screen.findByText(
        '1 accepted report checked, 0 changed. 1 of them could not be rebuilt and was left as it was: try again, or report it if it keeps failing.',
      ),
    ).toBeInTheDocument();
  });

  it('shows a refused re-check as the server words it, and keeps the queue', async () => {
    rows = [item()];
    recheck.mockRejectedValue(
      new ApiProblem(409, {
        title: 'Conflict',
        status: 409,
        code: 'concurrency',
        detail: 'A report changed meanwhile. Run it again.',
      }),
    );
    mount();
    await screen.findByText('Incident #10007');
    await userEvent.click(screen.getByRole('button', { name: 'Check accepted reports again' }));
    expect(await screen.findByText('A report changed meanwhile. Run it again.', { exact: false })).toBeInTheDocument();
    expect(screen.getByText('Incident #10007')).toBeInTheDocument();
  });
});
