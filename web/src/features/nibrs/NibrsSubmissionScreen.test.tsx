// A NIBRS submission's page with the router and the API replaced: what each status offers a holder of nibrs.submit and
// says (preparing, prepared, failed, sent, closed, withdrawn), nothing offered to a reader without it, the discard
// question once the file was downloaded, an item's outcome by hand, the state's copy on a 056, accepting the rest with and
// without the Texas confirmation, the stored responses, the held reports and the lists to add from, and a refusal shown as
// the server words it; axe on the page and on a dialog.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type {
  NibrsItemParams,
  NibrsSubmission,
  NibrsSubmissionItem,
  NibrsSubmissionResponse,
  NibrsSubmissionStatus,
} from './api';
import type { NibrsSubmissionView } from './listSearch';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({
  // The route and its parameters are shown as the link's address, so a test can see where it goes.
  Link: ({
    children,
    to,
    params,
    hash,
  }: {
    children: ReactNode;
    to: string;
    params?: Record<string, string>;
    hash?: string;
  }) => (
    <a
      href={`/app${Object.entries(params ?? {}).reduce((t, [k, v]) => t.replace(`$${k}`, v), to)}${hash ? `#${hash}` : ''}`}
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
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

const id = '0b0b0b0b-0000-4000-8000-000000000001';
let submission: NibrsSubmission;
let items: NibrsSubmissionItem[] = [];
const askedItems: NibrsItemParams[] = [];
const discard = vi.fn<(id: string, notUploaded: boolean) => Promise<void>>();
const outcome = vi.fn<(id: string, itemId: string, body: unknown) => Promise<void>>();
const accept = vi.fn<(id: string, on: string, nothingElse: boolean) => Promise<unknown>>();
const stateCopy = vi.fn<(id: string, itemId: string, on: string) => Promise<void>>();
const withdraw = vi.fn<(id: string) => Promise<void>>();
const sentCall = vi.fn<(id: string, on: string, reference: string | null) => Promise<void>>();
const prepare = vi.fn<(body: unknown) => Promise<{ id: string }>>();
const load = vi.fn<(id: string, file: Blob, query: Record<string, unknown>) => Promise<unknown>>();
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  nibrsSubmissionQuery: (sid: string) => ({
    queryKey: ['nibrs', 'submissions', 'detail', sid],
    queryFn: () => Promise.resolve(submission),
  }),
  nibrsSubmissionItemsQuery: (sid: string, params: NibrsItemParams) => ({
    queryKey: ['nibrs', 'submissions', 'detail', sid, 'items', params],
    queryFn: () => {
      askedItems.push(params);
      return Promise.resolve({ items, pageNumber: params.page, pageSize: params.size, totalCount: items.length });
    },
  }),
  nibrsUnmatchedQuery: (sid: string, page: number) => ({
    queryKey: ['nibrs', 'submissions', 'detail', sid, 'unmatched', page],
    queryFn: () =>
      Promise.resolve({
        submissionId: sid,
        page: {
          items: [
            {
              responseId: 'resp-1',
              responseSequence: 1,
              responseLine: 3,
              kind: 'Error',
              number: '999',
              returnedNumber: '26-NOTHERE',
              segmentLevel: '1',
              dataElement: null,
              message: 'No such incident.',
              valueInError: null,
            },
          ],
          pageNumber: 1,
          pageSize: 50,
          totalCount: 1,
        },
      }),
  }),
  nibrsDueQuery: (year: number, month: number) => ({
    queryKey: ['nibrs', 'due', year, month],
    queryFn: () =>
      Promise.resolve({
        year,
        month,
        startMonth: '2026-09',
        newGroupA: 2,
        newGroupB: 0,
        changed: 0,
        deletionNeeded: 0,
        beforeStartMonth: 0,
        currentMonth: '2026-12',
        dueOn: '2026-11-15',
        pastDueMonths: [],
      }),
  }),
  discardNibrsSubmission: (sid: string, notUploaded: boolean) => discard(sid, notUploaded),
  recordNibrsItemOutcome: (sid: string, itemId: string, body: unknown) => outcome(sid, itemId, body),
  acceptRemainingNibrsItems: (sid: string, on: string, nothingElse: boolean) => accept(sid, on, nothingElse),
  recordNibrsStateCopy: (sid: string, itemId: string, on: string) => stateCopy(sid, itemId, on),
  withdrawNibrsSubmission: (sid: string) => withdraw(sid),
  recordNibrsSubmissionSent: (sid: string, on: string, reference: string | null) => sentCall(sid, on, reference),
  loadNibrsResponse: (sid: string, file: Blob, query: Record<string, unknown>) => load(sid, file, query),
  prepareNibrsSubmission: (body: unknown) => prepare(body),
}));

const { NibrsSubmissionScreen } = await import('./NibrsSubmissionScreen');

const submit = ['nibrs.report', 'nibrs.submit', 'incident.read', 'arrest.read', 'citation.read'];

function make(status: NibrsSubmissionStatus, over: Partial<NibrsSubmission> = {}): NibrsSubmission {
  const sent = status === 'Sent' || status === 'Closed';
  return {
    summary: {
      id,
      reportingYear: 2026,
      reportingMonth: 10,
      sequence: 1,
      status,
      format: 'TexasDpsFlatFile',
      zeroReportRequested: false,
      preparedAtUtc: status === 'Preparing' ? null : '2026-11-03T15:00:00',
      sentOn: sent ? '2026-11-04' : null,
      newReportCount: 3,
      replacementCount: 1,
      deleteCount: 0,
      heldCount: 1,
      acceptedCount: status === 'Closed' ? 4 : 0,
      acceptedWithWarningsCount: 0,
      rejectedCount: 0,
      pendingCount: status === 'Sent' ? 4 : 0,
    },
    ori: 'TX0000000',
    reportsCargoTheft: false,
    failureReason: status === 'Failed' ? 'The agency’s ORI is not set.' : null,
    preparedByUserId: 'u',
    hasFile: status !== 'Preparing' && status !== 'Failed',
    fileLineCount: 12,
    fileDownloadedAtUtc: null,
    sentAtUtc: sent ? '2026-11-04T16:00:00' : null,
    stateReference: null,
    discardedAtUtc: null,
    withdrawnAtUtc: status === 'Withdrawn' ? '2026-11-05T16:00:00' : null,
    closedAtUtc: status === 'Closed' ? '2026-11-06T16:00:00' : null,
    responseCount: 0,
    includedReportCount: 0,
    includeRejectedFrom: null,
    itemsShown: 4,
    itemsNotShown: 0,
    responses: [],
    ...over,
  };
}

const item = (over: Partial<NibrsSubmissionItem> = {}): NibrsSubmissionItem => ({
  submissionId: id,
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
  outcome: 'None',
  outcomeAtUtc: null,
  outcomeSource: null,
  rejectedAfterAcceptance: false,
  rejectedUnchanged: false,
  deletedAtState: false,
  results: [],
  resultsWithheld: [],
  ...over,
});

const response = (over: Partial<NibrsSubmissionResponse> = {}): NibrsSubmissionResponse => ({
  id: 'resp-1',
  sequence: 1,
  fileName: 'eds-1.txt',
  kind: 'ErrorDataSet',
  hasEndingRecord: true,
  lineCount: 3,
  matchedCount: 2,
  unmatchedCount: 1,
  loadedAtUtc: '2026-11-07T15:00:00',
  removedAtUtc: null,
  ...over,
});

function mount(view: Partial<NibrsSubmissionView> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NibrsSubmissionScreen id={id} view={{ tab: 'written', outcome: undefined, page: 1, size: 50, ...view }} />
    </QueryClientProvider>,
  );
}

const actions = () => screen.queryByRole('group', { name: 'Submission actions' });
const actionNames = () =>
  actions()
    ? within(actions() as HTMLElement)
        .queryAllByRole('button')
        .map((b) => b.textContent?.trim())
    : [];

beforeEach(() => {
  permissions = submit;
  items = [item()];
  askedItems.length = 0;
  navigate.mockClear();
  for (const f of [discard, outcome, accept, stateCopy, withdraw, sentCall, load, prepare]) f.mockReset();
});

describe('a NIBRS submission’s page', () => {
  it('while preparing says so, offers nothing and lists no report', async () => {
    submission = make('Preparing');
    mount();
    expect(await screen.findByRole('heading', { level: 1, name: 'October 2026, submission 1' })).toBeInTheDocument();
    expect(screen.getByText(/The file is being built/)).toBeInTheDocument();
    expect(actionNames()).toEqual([]);
    expect(screen.queryByRole('heading', { name: 'Its reports' })).not.toBeInTheDocument();
    expect(askedItems).toEqual([]);
  });

  it('prepared, offers the download, record as sent and discard, and passes axe', async () => {
    submission = make('Prepared');
    const { container } = mount();
    await screen.findByText('Incident #10007');
    expect(actionNames()).toEqual(['Download file', 'Record as sent', 'Discard']);
    expect(screen.getByText('Ready to download')).toBeInTheDocument();
    expect(askedItems[0]).toEqual({ filter: 'Written', outcome: undefined, page: 1, size: 50 });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers no action to a reader without nibrs.submit', async () => {
    permissions = ['nibrs.report', 'incident.read'];
    submission = make('Sent', { responses: [response({ hasEndingRecord: true })] });
    mount();
    await screen.findByText('Incident #10007');
    expect(actions()).toBeNull();
    expect(screen.queryByRole('button', { name: /Download eds-1.txt/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Lines matched to no report' })).not.toBeInTheDocument();
  });

  it('failed, shows why and offers to prepare again or discard', async () => {
    submission = make('Failed');
    mount();
    expect(await screen.findByText(/The agency’s ORI is not set\./)).toBeInTheDocument();
    expect(actionNames()).toEqual(['Prepare again', 'Discard']);
  });

  it('asks, once the file was downloaded, that it was not uploaded before discarding', async () => {
    submission = make('Prepared', { fileDownloadedAtUtc: '2026-11-03T16:00:00' });
    discard.mockResolvedValue(undefined);
    const user = userEvent.setup();
    mount();
    expect(await screen.findByText('Downloaded, not recorded as sent')).toBeInTheDocument();
    await user.click(within(actions() as HTMLElement).getByRole('button', { name: 'Discard' }));
    const dialog = await screen.findByRole('dialog', { name: 'Discard this submission?' });
    expect((await axe(dialog)).violations).toEqual([]);
    await user.click(within(dialog).getByRole('button', { name: 'Discard' }));
    expect(discard).not.toHaveBeenCalled();
    expect(within(dialog).getByText(/Confirm the file was not uploaded/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('checkbox', { name: 'The file was not uploaded to the state' }));
    await user.click(within(dialog).getByRole('button', { name: 'Discard' }));
    expect(discard).toHaveBeenCalledWith(id, true);
    expect(await screen.findByText('Discarded. Its reports are due again.')).toBeInTheDocument();
  });

  it('discards a file never downloaded without asking about the upload', async () => {
    submission = make('Prepared');
    discard.mockResolvedValue(undefined);
    const user = userEvent.setup();
    mount();
    await user.click(
      within((await screen.findByRole('group', { name: 'Submission actions' })) as HTMLElement).getByRole('button', {
        name: 'Discard',
      }),
    );
    const dialog = await screen.findByRole('dialog', { name: 'Discard this submission?' });
    expect(within(dialog).queryByRole('checkbox')).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Discard' }));
    expect(discard).toHaveBeenCalledWith(id, false);
  });

  it('sent with no response, offers loading one and withdrawing; with its ending record loaded, accepting the rest', async () => {
    submission = make('Sent');
    const { unmount } = mount();
    await screen.findByText(/Load the response files the state returns/);
    expect(actionNames()).toEqual(['Download file', 'Load response', 'Withdraw']);
    unmount();

    submission = make('Sent', { responses: [response()], responseCount: 1 });
    mount();
    expect(await screen.findByText('eds-1.txt')).toBeInTheDocument();
    expect(actionNames()).toEqual(['Download file', 'Load response', 'Accept the rest']);
    expect(screen.getByRole('button', { name: 'Download eds-1.txt' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Remove eds-1.txt' })).toBeInTheDocument();
    // The line matched to no report, as the state wrote it.
    expect(await screen.findByText(/No such incident\./)).toBeInTheDocument();
  });

  it('offers removing only the latest response not removed', async () => {
    submission = make('Sent', {
      responses: [
        response(),
        response({ id: 'resp-2', fileName: 'wds.txt', kind: 'WarningDataSet', hasEndingRecord: false }),
        response({ id: 'resp-3', fileName: 'eds-2.txt', removedAtUtc: '2026-11-08T15:00:00' }),
      ],
    });
    mount();
    await screen.findByText('wds.txt');
    expect(screen.getByRole('button', { name: 'Remove wds.txt' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove eds-1.txt' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove eds-2.txt' })).not.toBeInTheDocument();
    expect(screen.getByText('Removed')).toBeInTheDocument();
  });

  it('accepts the rest of a Texas file only with DPS’s "nothing else", and says what was accepted', async () => {
    submission = make('Sent', { responses: [response()] });
    accept.mockResolvedValue({
      submissionId: id,
      acceptedCount: 3,
      acceptedWithWarningsCount: 1,
      leftPendingCount: 0,
      submissionStatus: 'Closed',
    });
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Accept the rest' }));
    const dialog = await screen.findByRole('dialog', { name: 'Accept the rest' });
    await user.click(within(dialog).getByRole('button', { name: 'Accept the rest' }));
    expect(accept).not.toHaveBeenCalled();
    expect(within(dialog).getAllByText('Confirm DPS reported nothing else.').length).toBeGreaterThan(0);
    await user.click(within(dialog).getByRole('checkbox', { name: 'DPS reported nothing else' }));
    await user.click(within(dialog).getByRole('button', { name: 'Accept the rest' }));
    await waitFor(() => expect(accept).toHaveBeenCalledWith(id, expect.stringMatching(/^\d{4}-\d{2}-\d{2}$/), true));
    expect(await screen.findByText(/3 accepted, 1 with warnings\. Every report has an outcome/)).toBeInTheDocument();
  });

  it('accepts the rest of an FBI file with no Texas confirmation to give', async () => {
    submission = make('Sent', { responses: [response()] });
    submission.summary.format = 'FbiFlatFile';
    accept.mockResolvedValue({
      submissionId: id,
      acceptedCount: 4,
      acceptedWithWarningsCount: 0,
      leftPendingCount: 0,
      submissionStatus: 'Closed',
    });
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Accept the rest' }));
    const dialog = await screen.findByRole('dialog', { name: 'Accept the rest' });
    expect(within(dialog).queryByRole('checkbox')).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Accept the rest' }));
    await waitFor(() => expect(accept).toHaveBeenCalledWith(id, expect.any(String), false));
  });

  it('shows a refusal by its code, as the server words it', async () => {
    submission = make('Sent', { responses: [response()] });
    accept.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'nibrs.submission.unmatched-errors',
        title: 'Refused',
        detail: 'An error names neither a line nor a report: record its outcome by hand first.',
      }),
    );
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Accept the rest' }));
    const dialog = await screen.findByRole('dialog', { name: 'Accept the rest' });
    await user.click(within(dialog).getByRole('checkbox', { name: 'DPS reported nothing else' }));
    await user.click(within(dialog).getByRole('button', { name: 'Accept the rest' }));
    expect(await within(dialog).findByText(/An error names neither a line nor a report/)).toBeInTheDocument();
  });

  it('records an item’s outcome by hand, with the state’s error numbers for a rejection', async () => {
    submission = make('Sent');
    items = [item({ outcome: 'Pending' })];
    outcome.mockResolvedValue(undefined);
    const user = userEvent.setup();
    mount();
    expect(await screen.findByText('Awaiting the state', { selector: 'span' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Record outcome of Incident #10007' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record the outcome of Incident #10007' });
    await user.click(within(dialog).getByRole('button', { name: /Outcome/ }));
    await user.click(await screen.findByRole('option', { name: 'Rejected' }));
    await user.click(within(dialog).getByRole('button', { name: 'Record outcome' }));
    expect(outcome).not.toHaveBeenCalled();
    await user.type(within(dialog).getByRole('textbox', { name: /State's error numbers/ }), '056, T-840');
    await user.click(within(dialog).getByRole('button', { name: 'Record outcome' }));
    await waitFor(() =>
      expect(outcome).toHaveBeenCalledWith(id, 'item-1', {
        outcome: 'Rejected',
        errors: ['056', 'T-840'],
        answeredOn: expect.stringMatching(/^\d{4}-\d{2}-\d{2}$/),
      }),
    );
    expect(await screen.findByText('Outcome of Incident #10007 recorded.')).toBeInTheDocument();
  });

  it('shows the state’s numbers and messages, and offers "The state holds a copy" on a 056', async () => {
    submission = make('Closed');
    items = [
      item({
        outcome: 'Rejected',
        results: [
          {
            kind: 'Error',
            number: '056',
            segmentLevel: '1',
            dataElement: '2',
            message: 'Duplicate incident.',
            valueInError: null,
            recordedByHand: false,
            responseLine: 1,
            submissionRecordNumber: 2,
          },
        ],
        resultsWithheld: ['A result about an arrestee is withheld.'],
      }),
      item({
        itemId: 'item-2',
        sourceRecordNumber: 10008,
        outcome: 'Rejected',
        rejectedAfterAcceptance: true,
        results: [
          {
            kind: 'Error',
            number: '652',
            segmentLevel: '6',
            dataElement: null,
            message: null,
            valueInError: '17',
            recordedByHand: false,
            responseLine: 2,
            submissionRecordNumber: 7,
          },
        ],
      }),
    ];
    stateCopy.mockResolvedValue(undefined);
    const user = userEvent.setup();
    mount();
    expect(await screen.findByText('Error 056, Level 1, DE 2')).toBeInTheDocument();
    expect(screen.getByText(/Duplicate incident\./)).toBeInTheDocument();
    expect(screen.getByText('A result about an arrestee is withheld.')).toBeInTheDocument();
    expect(screen.getByText('Rejected after acceptance')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'The state holds a copy of Incident #10008' })).not.toBeInTheDocument();
    // A rejection may be marked resolved.
    expect(screen.getByRole('button', { name: 'Record outcome of Incident #10008' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'The state holds a copy of Incident #10007' }));
    const dialog = await screen.findByRole('dialog', { name: 'The state holds a copy' });
    await user.click(within(dialog).getByRole('button', { name: "Record the state's copy" }));
    await waitFor(() => expect(stateCopy).toHaveBeenCalledWith(id, 'item-1', expect.any(String)));
  });

  it('withdrawn, says so and offers only the file again', async () => {
    submission = make('Withdrawn');
    mount();
    expect(await screen.findByText(/Withdrawn .*: its reports were due again\./)).toBeInTheDocument();
    expect(actionNames()).toEqual(['Download file']);
  });

  it('closed, says every report has an outcome and still takes a response', async () => {
    submission = make('Closed', { responses: [response()] });
    items = [item({ outcome: 'Accepted' })];
    mount();
    expect(await screen.findByText(/every report in it has an outcome/)).toBeInTheDocument();
    expect(actionNames()).toEqual(['Download file', 'Load response']);
    expect(await screen.findByText('Accepted', { selector: 'span' })).toBeInTheDocument();
    // An accepted report may still be rejected by hand: an error the state passed on after accepting it (D15).
    expect(screen.getByRole('button', { name: 'Record outcome of Incident #10007' })).toBeInTheDocument();
  });

  it('lists the held reports with why, linking to the record’s NIBRS section', async () => {
    submission = make('Prepared');
    items = [
      item({
        held: true,
        firstLine: null,
        lastLine: null,
        reportNumber: null,
        holdReasons: ['The check found errors: correct them on the record.'],
        heldRules: ['075', '101'],
        heldRulesNotShown: 2,
      }),
    ];
    mount({ tab: 'held' });
    expect(await screen.findByText('The check found errors: correct them on the record.')).toBeInTheDocument();
    expect(screen.getByText('075, 101')).toBeInTheDocument();
    expect(screen.getByText(/2 more not shown/)).toBeInTheDocument();
    // The React incident shows the report's last submission, so an incident's item opens its NIBRS section there.
    expect(screen.getByRole('link', { name: /Incident #10007/ })).toHaveAttribute(
      'href',
      '/app/incidents/11111111-1111-4111-8111-111111111111#sec-nibrs',
    );
    expect(askedItems[0]?.filter).toBe('Held');
  });

  it('opens an arrest’s item in the React arrest’s NIBRS section (classic B11)', async () => {
    submission = make('Prepared');
    items = [
      item({
        sourceKind: 'Arrest',
        sourceId: '44444444-4444-4444-8444-444444444444',
        sourceRecordNumber: 20031,
        reportType: 'GroupBArrest',
      }),
    ];
    mount();
    expect(await screen.findByRole('link', { name: /Arrest #20031/ })).toHaveAttribute(
      'href',
      '/app/arrests/44444444-4444-4444-8444-444444444444#sec-nibrs',
    );
  });

  it('opens a citation’s item in the React citation’s NIBRS section (classic B6a)', async () => {
    submission = make('Prepared');
    items = [
      item({
        sourceKind: 'Citation',
        sourceId: '33333333-3333-4333-8333-333333333333',
        sourceRecordNumber: 30005,
        reportType: 'GroupBArrest',
      }),
    ];
    mount();
    expect(await screen.findByRole('link', { name: /Citation #30005, opens its NIBRS section/ })).toHaveAttribute(
      'href',
      '/app/citations/33333333-3333-4333-8333-333333333333#sec-nibrs',
    );
  });

  it('prepares the month again with the reports chosen from the list to add', async () => {
    submission = make('Prepared');
    items = [
      item({ held: true, rejectedUnchanged: true, holdReasons: ['Rejected before and unchanged.'] }),
      item({
        itemId: 'item-2',
        sourceKind: 'Arrest',
        sourceId: '22222222-2222-4222-8222-222222222222',
        sourceRecordNumber: 30001,
        held: true,
        deletedAtState: true,
      }),
    ];
    const user = userEvent.setup();
    mount({ tab: 'listed' });
    const prepareButton = await screen.findByRole('button', { name: /Prepare again with these/ });
    expect(prepareButton).toBeDisabled();
    await user.click(await screen.findByRole('checkbox', { name: 'Add Arrest #30001 to the next preparation' }));
    expect(screen.getByRole('button', { name: 'Prepare again with these (1)' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Prepare again with these (1)' }));
    const dialog = await screen.findByRole('dialog', { name: 'Prepare October 2026 again' });
    expect(within(dialog).getByText(/Adds the report you chose/)).toBeInTheDocument();
    prepare.mockResolvedValue({ id: 'next-3' });
    await user.click(within(dialog).getByRole('button', { name: 'Prepare' }));
    // The record's kind and id, never the item's.
    await waitFor(() =>
      expect(prepare).toHaveBeenCalledWith({
        year: 2026,
        month: 10,
        zeroReport: false,
        include: [{ kind: 'Arrest', id: '22222222-2222-4222-8222-222222222222' }],
      }),
    );
  });

  it('offers Withdraw while no response is loaded, the server refusing once an outcome reached a report', async () => {
    submission = make('Sent');
    submission.summary.acceptedCount = 1;
    withdraw.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'nibrs.submission.has-outcomes',
        title: 'Refused',
        detail: 'An outcome is recorded on a report, so it can’t be withdrawn.',
      }),
    );
    const user = userEvent.setup();
    mount();
    await screen.findByText(/Load the response files the state returns/);
    expect(actionNames()).toEqual(['Download file', 'Load response', 'Withdraw']);
    await user.click(within(actions() as HTMLElement).getByRole('button', { name: 'Withdraw' }));
    await user.click(
      within(await screen.findByRole('alertdialog', { name: 'Withdraw this submission?' })).getByRole('button', {
        name: 'Withdraw',
      }),
    );
    expect(
      await screen.findByText('An outcome is recorded on a report, so it can’t be withdrawn.'),
    ).toBeInTheDocument();
  });

  it('prepares the month again with every report the state rejected in a sent submission', async () => {
    submission = make('Closed');
    submission.summary.rejectedCount = 2;
    prepare.mockResolvedValue({ id: 'next-1' });
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Prepare again with its rejected reports' }));
    const dialog = await screen.findByRole('dialog', { name: 'Prepare October 2026' });
    expect(
      within(dialog).getByText('Adds every report the state rejected in the earlier submission.'),
    ).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Prepare' }));
    await waitFor(() =>
      expect(prepare).toHaveBeenCalledWith({ year: 2026, month: 10, zeroReport: false, includeRejectedFrom: id }),
    );
    expect(navigate).toHaveBeenCalledWith({
      to: '/nibrs/submissions/$submissionId',
      params: { submissionId: 'next-1' },
      search: {},
    });
  });

  it('prepares a failed month again as it was asked for', async () => {
    submission = make('Failed', { includeRejectedFrom: 'earlier-1' });
    submission.summary.zeroReportRequested = true;
    prepare.mockResolvedValue({ id: 'next-2' });
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Prepare again' }));
    const dialog = await screen.findByRole('dialog', { name: 'Prepare October 2026' });
    expect(within(dialog).getByRole('checkbox', { name: /Send a zero report/ })).toBeChecked();
    await user.click(within(dialog).getByRole('button', { name: 'Prepare' }));
    await waitFor(() =>
      expect(prepare).toHaveBeenCalledWith({
        year: 2026,
        month: 10,
        zeroReport: true,
        includeRejectedFrom: 'earlier-1',
      }),
    );
  });

  it('offers by hand only the outcomes the server takes from the item’s outcome now', async () => {
    submission = make('Closed');
    items = [
      item({ outcome: 'Accepted' }),
      item({ itemId: 'item-2', sourceRecordNumber: 10008, outcome: 'Rejected' }),
      item({ itemId: 'item-3', sourceRecordNumber: 10009, outcome: 'Resolved' }),
    ];
    const user = userEvent.setup();
    mount();
    await screen.findByRole('button', { name: 'Record outcome of Incident #10007' });
    const options = async (name: string) => {
      await user.click(screen.getByRole('button', { name: `Record outcome of ${name}` }));
      const dialog = await screen.findByRole('dialog', { name: `Record the outcome of ${name}` });
      await user.click(within(dialog).getByRole('button', { name: /Outcome/ }));
      const shown = (await screen.findAllByRole('option')).map((o) => o.textContent);
      await user.keyboard('{Escape}');
      await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
      return shown;
    };
    // Accepted again records the acceptance on the report; rejected again adds error numbers not kept yet (a 056).
    expect(await options('Incident #10007')).toEqual(['Accepted', 'Rejected']);
    expect(await options('Incident #10008')).toEqual(['Rejected', 'Resolved']);
    expect(await options('Incident #10009')).toEqual(['Rejected']);
  });

  it('offers "The state holds a copy" on a duplicate rejection the clerk marked resolved', async () => {
    submission = make('Closed');
    items = [
      item({
        outcome: 'Resolved',
        results: [
          {
            kind: 'Error',
            number: '759',
            segmentLevel: '6',
            dataElement: null,
            message: null,
            valueInError: null,
            recordedByHand: true,
            responseLine: null,
            submissionRecordNumber: null,
          },
        ],
      }),
    ];
    mount();
    expect(
      await screen.findByRole('button', { name: 'The state holds a copy of Incident #10007' }),
    ).toBeInTheDocument();
    expect(screen.getByText('(recorded by hand)', { exact: false })).toBeInTheDocument();
  });

  it('records the file as sent on the day and with the reference given', async () => {
    submission = make('Prepared');
    sentCall.mockResolvedValue(undefined);
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Record as sent' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record as sent' });
    await user.type(within(dialog).getByRole('textbox', { name: "State's reference" }), 'DPS-1');
    await user.click(within(dialog).getByRole('button', { name: 'Record as sent' }));
    await waitFor(() =>
      expect(sentCall).toHaveBeenCalledWith(id, expect.stringMatching(/^\d{4}-\d{2}-\d{2}$/), 'DPS-1'),
    );
    expect(await screen.findByText(/Recorded as sent\./)).toBeInTheDocument();
  });

  it('loads a response as it is, and sends it again confirmed when it also fits another submission', async () => {
    submission = make('Sent');
    load
      .mockRejectedValueOnce(
        new ApiProblem(422, {
          status: 422,
          code: 'nibrs.submission.response-ambiguous',
          title: 'Refused',
          detail: 'This response also fits another submission of the month.',
        }),
      )
      .mockResolvedValueOnce({
        responseId: 'r',
        submissionId: id,
        sequence: 1,
        kind: 'ErrorDataSet',
        hasEndingRecord: true,
        endingRecordLoaded: true,
        lineCount: 2,
        matchedCount: 1,
        unmatchedCount: 0,
        rejectedCount: 1,
        warnedCount: 0,
        rejectedAfterAcceptanceCount: 0,
        leftForClerkCount: 0,
        deletionsRecorded: 0,
        replacementsRecorded: 0,
        submissionStatus: 'Sent',
        unmatched: [],
        whyOther: null,
      });
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Load response' }));
    const dialog = await screen.findByRole('dialog', { name: 'Load a response' });
    expect((await axe(dialog)).violations).toEqual([]);
    // Nothing is sent without a file.
    await user.click(within(dialog).getByRole('button', { name: 'Load response' }));
    expect(load).not.toHaveBeenCalled();
    expect(within(dialog).getAllByText('Choose the response file.').length).toBeGreaterThan(0);
    const file = new File(['EDS LINE\r\n'], 'eds-1.txt', { type: 'text/plain' });
    await user.upload(dialog.querySelector('input[type="file"]') as HTMLInputElement, file);
    expect(within(dialog).getByText('Chosen: eds-1.txt')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Load response' }));
    expect(
      await within(dialog).findByText('This response also fits another submission of the month.'),
    ).toBeInTheDocument();
    expect(load).toHaveBeenLastCalledWith(
      id,
      file,
      expect.objectContaining({ fileName: 'eds-1.txt', thisSubmissionConfirmed: false }),
    );
    await user.click(within(dialog).getByRole('checkbox', { name: "This response is this submission's" }));
    await user.click(within(dialog).getByRole('button', { name: 'Load response' }));
    await waitFor(() =>
      expect(load).toHaveBeenLastCalledWith(id, file, expect.objectContaining({ thisSubmissionConfirmed: true })),
    );
    expect(
      await screen.findByText(
        'Loaded eds-1.txt: an Error Data Set of 2 lines with its ending record; 1 matched, 1 rejected, 0 with warnings, 0 not matched.',
      ),
    ).toBeInTheDocument();
  });
});
