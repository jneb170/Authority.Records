// What was sent (1G.0 PR 14) with the router and the API replaced: a record held back keeps its place, set apart and with its reason;
// what a reader who may not know of court orders is told each time; the filters; the print; what a message said, read only when
// asked for; and "Send again", offered only to who may be told what becomes of a named record.
import { useEffect, useState, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { Deliveries, Delivery } from './deliveries';
import type { DeliveryRecord, LedgerLine, LineStateReport } from './ledger';
import type { DeliveryRecordsSearch, LedgerSearch } from './listSearch';
import { aCadConnection } from './testConnection';

type Search = Record<string, unknown>;
let current: Search = {};
let setSearch: (change: (prev: Search) => Search) => void = () => undefined;
const navigate = vi.fn(({ search }: { search: Search | ((prev: Search) => Search) }) => {
  setSearch((prev) => (typeof search === 'function' ? search(prev) : search));
  return Promise.resolve();
});
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({
    children,
    to,
    params = {},
    search = {},
  }: {
    children: ReactNode;
    to: string;
    params?: Record<string, string>;
    search?: Search;
  }) => (
    <a
      href={`/app${Object.entries(params).reduce((p, [k, v]) => p.replace(`$${k}`, v), to)}`}
      onClick={(e) => {
        e.preventDefault();
        if (to === '/admin/interfaces/ledger') setSearch(() => search);
      }}
    >
      {children}
    </a>
  ),
  useNavigate: () => navigate,
}));
const custodian = ['interface.audit', 'interface.read', 'interface.replay', 'interface.content'];
let user = { userId: 'me', isDemoUser: false, permissions: custodian };
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => user,
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } }),
}));

const connection = aCadConnection({ status: 'Live', name: 'County jail link' });
const line = (change: Partial<LedgerLine> = {}): LedgerLine => ({
  id: '0f0f0f0f-0000-4000-8000-0000000000b1',
  atUtc: '2026-12-21T18:00:00',
  connectionId: connection.id,
  connectionName: 'County jail link',
  party: 'Collin County Jail',
  partyOri: 'TX0430000',
  destinationKind: 'Jail',
  destinationKindLabel: 'Jail',
  messageType: 'Booking',
  recordType: 'Arrest',
  recordId: '0f0f0f0f-0000-4000-8000-0000000000c1',
  recordNumber: 'A-26-0007',
  recordNotShown: false,
  recordVoided: false,
  outcome: 'Sent',
  reasons: [],
  changes: [],
  fields: ['Name', 'Date of birth', 'Charges'],
  releaseTable: '2026-12',
  sentBefore: false,
  contentKeptUntilUtc: '2027-01-21T18:00:00',
  stateReport: null,
  ...change,
});
/** A monthly report to the state (PR 16), as the server gives its line to who may not open the submission. */
const stateReport = (change: Partial<LineStateReport> = {}): LedgerLine =>
  line({
    id: '0f0f0f0f-0000-4000-8000-0000000000b3',
    connectionId: null,
    connectionName: null,
    party: 'The state’s crime reporting program',
    partyOri: null,
    destinationKind: 'StateCrimeReporting',
    destinationKindLabel: 'State crime reporting',
    messageType: 'Monthly report to the state (NIBRS)',
    recordType: 'NibrsSubmission',
    recordId: null,
    recordNumber: null,
    fields: [],
    releaseTable: null,
    contentKeptUntilUtc: null,
    stateReport: {
      name: 'November 2026, submission 5',
      sentOn: '2026-12-03',
      standing: 'The state has answered all of it',
      reports: null,
      ...change,
    },
  });
const counts = { new: 41, changed: 3, deleted: 1, held: 2, noAnswer: 0, rejected: 4, isZeroReport: false };
const held = line({
  id: '0f0f0f0f-0000-4000-8000-0000000000b2',
  atUtc: '2026-12-21T17:00:00',
  outcome: 'Withheld',
  reasons: [{ reason: 'AboutAChild', label: 'About a child' }],
  fields: [],
  releaseTable: null,
  sentBefore: true,
  contentKeptUntilUtc: null,
  recordNumber: 'A-26-0006',
});
const delivery = (change: Partial<Delivery> = {}): Delivery => ({
  connectionId: connection.id,
  connectionName: 'County jail link',
  status: 'Live',
  problem: null,
  waiting: 0,
  late: 0,
  failures: [],
  lastSentUtc: null,
  sendAgainRefusal: null,
  needs: [],
  ...change,
});
const failed: DeliveryRecord = {
  recordType: 'Arrest',
  recordId: '0f0f0f0f-0000-4000-8000-0000000000c2',
  recordNumber: 'A-26-0003',
  recordVoided: false,
  messageType: 'Booking',
  sinceUtc: '2026-12-21T15:00:00',
  tries: 1,
  cause: 'RecordRefused',
  causeLabel: 'The other system refused the record',
  reason: 'Not one of our codes.',
  nextTryUtc: null,
  sentUtc: null,
};

let lines: LedgerLine[] = [];
let status = 'Live';
let leftOut = false;
let tells = true;
let deliveriesFail = false;
let records: DeliveryRecord[] = [];
let deliveries: Deliveries;
const get = vi.fn();
const post = vi.fn();
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init: { params?: unknown }) => {
      get(path, init.params);
      const answer = (data: unknown) => Promise.resolve({ data });
      const pageOf = (items: unknown[]) => ({ items, totalCount: items.length, pageNumber: 1, pageSize: 50 });
      if (path.endsWith('/content'))
        return answer({
          entryId: lines[0]?.id,
          atUtc: '2026-12-21T18:00:00',
          party: 'Collin County Jail',
          messageType: 'Booking',
          fields: [{ name: 'Name', value: 'GRAVES, DALE' }],
          lists: [{ name: 'Charges', items: [[{ name: 'Offense', value: 'THEFT' }]] }],
        });
      if (path.endsWith('/interfaces/ledger'))
        return answer({ ...pageOf(lines), courtOrdersLeftOut: leftOut, tellsOfCourtOrders: tells });
      if (path.endsWith('/deliveries/records')) return answer(pageOf(records));
      if (path.endsWith('/interfaces/deliveries'))
        return deliveriesFail ? Promise.reject(new ApiProblem(500, { title: 'It broke.' })) : answer(deliveries);
      if (path.endsWith('/connections/{id}')) return answer({ ...connection, status });
      return answer([{ ...connection, status }]);
    },
    POST: async (path: string, init: { body?: unknown }) => ({ data: (await post(path, init.body)) as unknown }),
  },
}));
const download = vi.fn();
vi.mock('../../api/download', () => ({
  fetchFile: async (send: () => Promise<unknown>, name: string) => {
    await send();
    return { fileName: name };
  },
  saveFile: (file: unknown) => void download(file),
}));

const { LedgerScreen } = await import('./LedgerScreen');
const { DeliveryRecordsScreen } = await import('./DeliveryRecordsScreen');
const { ledgerSearch, deliveryRecordsSearch } = await import('./listSearch');
const { periodSentAgain, whyNotSentAgain } = await import('./ledger');

function Host({ start, children }: { start: Search; children: (search: Search) => ReactNode }) {
  const [search, set] = useState(start);
  useEffect(() => {
    setSearch = set;
  }, []);
  useEffect(() => {
    current = search;
  }, [search]);
  return children(search);
}
const mount = (start: Search, children: (search: Search) => ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Host start={start}>{children}</Host>
    </QueryClientProvider>,
  );
const ledger = (start: LedgerSearch = {}) => mount(start, (search) => <LedgerScreen search={search} />);
const notSent = (start: DeliveryRecordsSearch = {}) =>
  mount(start, (search) => <DeliveryRecordsScreen connectionId={connection.id} search={search} />);
const asked = (path: string) =>
  get.mock.calls.filter(([p]) => (p as string).endsWith(path)).map(([, params]) => params as { query: Search });
const rowOf = async (number: string) => (await screen.findByText(number)).closest('[role="row"]') as HTMLElement;

beforeEach(() => {
  user = { userId: 'me', isDemoUser: false, permissions: custodian };
  lines = [line(), held];
  leftOut = false;
  tells = true;
  deliveriesFail = false;
  status = 'Live';
  records = [failed];
  deliveries = {
    connections: [delivery()],
    courtOrdersLeftOut: false,
    mayListRecords: true,
    allHeldUpSinceUtc: null,
  };
  vi.clearAllMocks();
});

it('keeps a record that was held back in its place, set apart, with the reason in words', async () => {
  const { container } = ledger();
  const [sent, back] = [await rowOf('A-26-0007'), await rowOf('A-26-0006')];
  expect(sent).toHaveTextContent('Dec 21, 2026, 12:00 CST');
  expect(sent).toHaveTextContent('Collin County Jail');
  expect(sent).toHaveTextContent('3 fields');
  expect(back).toHaveTextContent('Held back');
  expect(back).toHaveTextContent('About a child. Something about it was sent there before');
  expect(back.className).toMatch(/hatched/);
  expect(sent.className).not.toMatch(/hatched/);
  expect(screen.getByText('A hatched line was held back: it was not sent.')).toBeInTheDocument();
  expect(screen.queryByText(/court orders/)).toBeNull();
  expect((await axe(container)).violations).toEqual([]);
});

it('links to no voided record, and says in words which it may not name', async () => {
  lines = [
    line({ recordVoided: true, messageType: 'Arrest cancelled' }),
    line({ id: 'x2', recordId: null, recordNumber: null, recordNotShown: true }),
    line({
      id: 'x3',
      recordId: null,
      recordNumber: null,
      outcome: 'Withheld',
      reasons: [{ reason: 'SealedByOrder', label: 'Sealed by a court' }],
    }),
  ];
  ledger();
  expect(await screen.findByText('A-26-0007 (voided)')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: /A-26-0007/ })).toBeNull();
  expect(screen.getByText('One you may not see')).toBeInTheDocument();
  expect(screen.getByText('A sealed record')).toBeInTheDocument();
});

it('tells who may not know of court orders that lines are left out, with no line at all too', async () => {
  leftOut = true;
  lines = [];
  ledger();
  expect(
    await screen.findByText(/Lines about court orders are left out here, whether or not there are any/),
  ).toBeInTheDocument();
  expect(screen.getByText('Nothing that you may see has been sent or held back.')).toBeInTheDocument();
});

it('asks for what the address says, and for nothing while the last day is before the first', async () => {
  const { unmount } = ledger({ outcome: 'Withheld', reason: 'AboutAChild', from: '2026-12-01', before: true });
  await rowOf('A-26-0006');
  expect(asked('/interfaces/ledger').at(-1)?.query).toEqual({
    page: 1,
    pageSize: 50,
    outcome: 'Withheld',
    reason: 'AboutAChild',
    from: '2026-12-01',
    sentBefore: true,
  });
  await userEvent.click(screen.getByRole('button', { name: 'Show them all' }));
  await waitFor(() => expect(asked('/interfaces/ledger').at(-1)?.query).toEqual({ page: 1, pageSize: 50 }));
  unmount();

  get.mockClear();
  ledger({ from: '2026-12-05', to: '2026-12-04' });
  expect(await screen.findByText('The last day is before the first.')).toBeInTheDocument();
  expect(asked('/interfaces/ledger')).toEqual([]);
  expect(screen.getByRole('button', { name: 'Print the list' })).toBeDisabled();
});

it('narrows by a day only once it is a day, and drops what an address cannot mean', async () => {
  ledger({ page: 3 });
  await rowOf('A-26-0007');
  fireEvent.change(screen.getByLabelText('From'), { target: { value: '0002-12-01' } });
  expect(current).toEqual({ page: 3 });
  fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-12-01' } });
  await waitFor(() => expect(current).toEqual({ from: '2026-12-01', page: undefined, item: undefined }));
  expect(ledgerSearch.parse({ outcome: 'Lost', reason: 'x', from: '12/1', item: 'A-26-0007' })).toEqual({});
  expect(deliveryRecordsSearch.parse({ view: 'All', cause: 'None', reason: 'zz' })).toEqual({});
});

it('shows an auditor who may not read the connections the list, with nothing that they would be refused', async () => {
  user = { ...user, permissions: ['interface.audit'] };
  ledger({ item: line().id });
  const dialog = await screen.findByRole('dialog');
  expect(dialog).toHaveTextContent('TX0430000');
  expect(dialog).toHaveTextContent('These fields: Name, Date of birth, Charges.');
  expect(within(dialog).queryByRole('button', { name: /Send again|Show/ })).toBeNull();
  // No connection is offered to them by name; the reports to the state, which no connection has, are.
  expect(screen.queryByText('County jail link', { ignore: 'dd' })).toBeNull();
  expect(asked('/interfaces/connections')).toEqual([]);
  expect(asked('/interfaces/deliveries')).toEqual([]);
});

it('prints the list as it is narrowed, for whom the copy is', async () => {
  ledger({ outcome: 'Withheld' });
  await rowOf('A-26-0006');
  await userEvent.click(screen.getByRole('button', { name: 'Print the list' }));
  const dialog = await screen.findByRole('dialog', { name: 'Print the list' });
  expect(dialog).toHaveTextContent('2 lines, as the list is narrowed now');
  // To who is told of court orders: the paper may name a record that one is about.
  expect(dialog).toHaveTextContent('Give it only to someone who may know of them.');
  await userEvent.type(within(dialog).getByLabelText('Copy for'), ' City auditor ');
  await userEvent.click(within(dialog).getByRole('button', { name: 'Print (PDF)' }));
  await waitFor(() => expect(download).toHaveBeenCalled());
  expect(post).toHaveBeenCalledWith('/api/v1/interfaces/ledger/print', {
    source: null,
    connectionId: null,
    outcome: 'Withheld',
    reason: null,
    from: null,
    to: null,
    sentBefore: false,
    recipient: 'City auditor',
  });
});

it('lists a monthly report to the state by its month, and says how many reports it holds only as the server does', async () => {
  lines = [line(), stateReport()];
  const { container, unmount } = ledger();
  const row = await rowOf('November 2026, submission 5');
  expect(row).toHaveTextContent('Sent on Dec 3, 2026. The state has answered all of it');
  // It can stand under another day than the one that was asked for, so the list says why.
  expect(screen.getByText(/From and To go by the day it was sent on/)).toBeInTheDocument();
  expect(row).toHaveTextContent('The state’s crime reporting program');
  // Its page answers nobody without nibrs.report, whom the server gives no counts.
  expect(within(row).queryByRole('link', { name: /November/ })).toBeNull();
  await userEvent.click(within(row).getByRole('link'));
  let dialog = await screen.findByRole('dialog');
  expect(dialog).toHaveTextContent('Which report, and to whom');
  expect(dialog).toHaveTextContent('None: a person sends it');
  expect(dialog).toHaveTextContent('How many reports it holds is told only to who works on the reports to the state.');
  expect(within(dialog).queryByRole('button', { name: /Send again|Show/ })).toBeNull();
  expect(dialog).not.toHaveTextContent(/No field is named|The other system said/);
  expect((await axe(container)).violations).toEqual([]);
  unmount();

  lines = [stateReport({ reports: counts })];
  ledger({ item: stateReport().id });
  dialog = await screen.findByRole('dialog');
  expect(within(dialog).getByRole('link', { name: 'November 2026, submission 5' })).toHaveAttribute(
    'href',
    `/app/nibrs/submissions/${stateReport().id}`,
  );
  expect(within(dialog).getByText('New reports').nextSibling).toHaveTextContent('41');
  expect(within(dialog).getByText('Kept out of the file').nextSibling).toHaveTextContent('2');
  // None waits for an answer, so there is no line that says 0.
  expect(within(dialog).queryByText('Not answered yet')).toBeNull();
});

it('says of a report that nobody recorded as sent when its file was taken out, and of an empty one that there was nothing to report', async () => {
  const standing = 'Its file was taken out to be sent, and nobody has recorded that it was. The state may have it';
  lines = [stateReport({ sentOn: null, standing, reports: { ...counts, new: 0, noAnswer: 2, isZeroReport: true } })];
  ledger({ item: stateReport().id });
  const dialog = await screen.findByRole('dialog');
  expect(dialog).toHaveTextContent(`${standing}.`);
  expect(within(dialog).getByText('File first taken out').nextSibling).toHaveTextContent('Dec 21, 2026, 12:00 CST');
  expect(within(dialog).queryByText('Sent on')).toBeNull();
  expect(dialog).toHaveTextContent('It says that there was nothing to report for its month.');
  // It can delete a report of another month beside that.
  expect(within(dialog).queryByText('New reports')).toBeNull();
  expect(within(dialog).getByText('Reports to delete').nextSibling).toHaveTextContent('1');
});

it('shows the reports to the state alone, and asks of them nothing that only a record can be asked for', async () => {
  leftOut = true;
  lines = [stateReport()];
  // As an address can be typed: the choices that are not theirs are let go.
  ledger({
    source: 'StateReports',
    connection: connection.id,
    outcome: 'Withheld',
    reason: 'AboutAChild',
    before: true,
  });
  await rowOf('November 2026, submission 5');
  expect(asked('/interfaces/ledger').at(-1)?.query).toEqual({ page: 1, pageSize: 50, source: 'StateReports' });
  expect(screen.queryByLabelText(/Why it was held back/)).toBeNull();
  expect(screen.queryByRole('checkbox')).toBeNull();
  // None of them is about a court order, so there is nothing to say of those.
  expect(screen.queryByText(/court orders/)).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Print the list' }));
  const dialog = await screen.findByRole('dialog');
  expect(dialog).toHaveTextContent('with what was recorded of each and never how many reports it holds.');
  expect(dialog).not.toHaveTextContent(/court order|names of the fields/);
  await userEvent.click(within(dialog).getByRole('button', { name: 'Print (PDF)' }));
  await waitFor(() => expect(post).toHaveBeenCalled());
  expect(post.mock.calls[0]?.[1]).toMatchObject({ source: 'StateReports', connectionId: null, reason: null });
});

it('chooses the reports to the state among the connections, and lets go of what is not theirs', async () => {
  ledger({ connection: connection.id, outcome: 'Withheld', reason: 'AboutAChild', from: '2026-12-01', before: true });
  await rowOf('A-26-0007');
  await userEvent.click(screen.getByRole('button', { name: /Connection/ }));
  await userEvent.click(await screen.findByRole('option', { name: 'Monthly reports to the state' }));
  await waitFor(() => expect(ledgerSearch.parse(current)).toEqual({ source: 'StateReports', from: '2026-12-01' }));
  await userEvent.click(screen.getByRole('button', { name: /Connection/ }));
  await userEvent.click(await screen.findByRole('option', { name: 'County jail link' }));
  await waitFor(() => expect(ledgerSearch.parse(current)).toEqual({ connection: connection.id, from: '2026-12-01' }));
});

it('reads what a message said only when asked, and again each time', async () => {
  ledger({ item: line().id });
  const dialog = await screen.findByRole('dialog');
  expect(asked('/content')).toEqual([]);
  await userEvent.click(within(dialog).getByRole('button', { name: 'Show what it said' }));
  expect(await within(dialog).findByText('GRAVES, DALE')).toBeInTheDocument();
  expect(within(dialog).getByText('Charges, no. 1')).toBeInTheDocument();
  await userEvent.click(within(dialog).getByRole('button', { name: 'Hide what it said' }));
  expect(within(dialog).queryByText('GRAVES, DALE')).toBeNull();
  await userEvent.click(within(dialog).getByRole('button', { name: 'Show what it said' }));
  await waitFor(() => expect(asked('/content')).toHaveLength(2));
});

it('sends a named record again, and says nothing of what became of it', async () => {
  ledger({ item: line().id });
  const dialog = await screen.findByRole('dialog');
  await userEvent.click(await within(dialog).findByRole('button', { name: 'Send again' }));
  await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Send again' }));
  expect(await screen.findByText('A-26-0007 is sent again')).toBeInTheDocument();
  expect(post).toHaveBeenCalledWith('/api/v1/interfaces/connections/{id}/send-again/record', {
    recordType: 'Arrest',
    recordId: line().recordId,
  });
});

it('offers no named record to send again to who may not know of court orders, nor where the connection cannot send', async () => {
  leftOut = true;
  const first = ledger({ item: line().id });
  await screen.findByRole('dialog');
  expect(screen.queryByRole('button', { name: 'Send again' })).toBeNull();
  expect(asked('/interfaces/deliveries')).toEqual([]);
  first.unmount();

  leftOut = false;
  deliveries.connections = [delivery({ sendAgainRefusal: 'The connection is paused.' })];
  ledger({ item: line().id });
  expect(await screen.findByText(/It cannot be sent again now. The connection is paused./)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Send again' })).toBeNull();
});

it('lists the records that failed for a cause, with why, and sends one again', async () => {
  const { container } = notSent({ cause: 'RecordRefused', reason: 'aaaaaaaaaaaaaaaa' });
  const row = await rowOf('A-26-0003');
  expect(row).toHaveTextContent('The other system refused the record. Not one of our codes.');
  expect(asked('/deliveries/records').at(-1)?.query).toEqual({
    view: 'Failed',
    page: 1,
    pageSize: 50,
    cause: 'RecordRefused',
    reasonKey: 'aaaaaaaaaaaaaaaa',
  });
  expect((await axe(container)).violations).toEqual([]);
  post.mockRejectedValueOnce(new ApiProblem(409, { title: 'The connection is paused.' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Send again: A-26-0003' }));
  await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Send again' }));
  expect(await screen.findByText(/Could not send it again/)).toBeInTheDocument();
});

it('warns before a print that can name an order, by what the server says and not by whether lines are left out', async () => {
  // Who reads the register and carries no order out: some lines are left out, and one can still give an order as the reason.
  leftOut = true;
  const first = ledger();
  await rowOf('A-26-0006');
  await userEvent.click(screen.getByRole('button', { name: 'Print the list' }));
  expect(await screen.findByRole('dialog', { name: 'Print the list' })).toHaveTextContent(
    'Give it only to someone who',
  );
  first.unmount();

  tells = false;
  ledger();
  await rowOf('A-26-0006');
  await userEvent.click(screen.getByRole('button', { name: 'Print the list' }));
  expect(await screen.findByRole('dialog', { name: 'Print the list' })).not.toHaveTextContent(/court order/);
});

it('says that a retired connection is why nothing is sent again, on a line and in the list', async () => {
  status = 'Retired';
  deliveries.connections = [];
  const first = ledger({ item: line().id });
  expect(await screen.findByText(/It cannot be sent again now. The connection is retired/)).toBeInTheDocument();
  first.unmount();
  // While it is not known which it is, neither is claimed.
  expect(whyNotSentAgain(undefined, undefined)).toBe('The connection is retired, or no live rule sends records on it.');
  notSent();
  expect(await screen.findByText(/The connection is retired, so nothing is sent on it/)).toBeInTheDocument();
});

it('says that a record sent again waits while the check after a restore holds everything up', async () => {
  deliveries.allHeldUpSinceUtc = '2026-12-21T15:00:00';
  notSent();
  await userEvent.click(await screen.findByRole('button', { name: 'Send again: A-26-0003' }));
  await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Send again' }));
  expect(await screen.findByText(/Nothing is sent to any system now, until the check/)).toBeInTheDocument();
  expect(screen.getByText('A-26-0003 is to be sent again later')).toBeInTheDocument();
  expect(screen.queryByText(/is sent again/)).toBeNull();
});

it('says when it could not see whether the records can be sent again, instead of only leaving the button out', async () => {
  deliveriesFail = true;
  notSent();
  await rowOf('A-26-0003');
  expect(await screen.findByText(/Could not see whether they can be sent again/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Send again/ })).toBeNull();
});

it('lists the records that wait with when each is tried, and sends none of them', async () => {
  records = [{ ...failed, cause: null, causeLabel: null, reason: null, nextTryUtc: '2026-12-21T18:30:00' }];
  notSent({ cause: 'RecordRefused' });
  await userEvent.click(await screen.findByRole('tab', { name: 'Waiting' }));
  await waitFor(() =>
    expect(asked('/deliveries/records').at(-1)?.query).toEqual({ view: 'Waiting', page: 1, pageSize: 50 }),
  );
  expect(await rowOf('A-26-0003')).toHaveTextContent('Dec 21, 2026, 12:30 CST');
  expect(screen.queryByRole('button', { name: /again/ })).toBeNull();
});

it('says of days sent again what it may: the count, and that sealed and held ones are not in it', () => {
  expect(periodSentAgain(1).title).toBe('1 record of these days is looked at again.');
  for (const n of [0, 2]) expect(periodSentAgain(n).text).toContain('is never counted');
});
