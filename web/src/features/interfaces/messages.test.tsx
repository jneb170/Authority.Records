// The message monitor with the router and the API replaced: one card per cause with what to do about it, processing a cause
// again and following it to its end, the open message, what it carried read once and only when asked for, what each
// permission shows, the days without a message, and the gaps in the call numbers.
import { useEffect, useState, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { MessagesSearch, TrafficSearch } from './listSearch';
import { needsAttention, type Deliveries, type Delivery } from './deliveries';
import type { StateReport, StateReports } from './stateReports';
import type { Message, MessageGroup, MessageItem } from './messages';
import { aBatch, aCadConnection } from './testConnection';

type Search = Record<string, unknown>;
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
    'aria-label': label,
  }: {
    children: ReactNode;
    to: string;
    params?: Record<string, string>;
    search?: Search;
    'aria-label'?: string;
  }) => {
    const path = Object.entries(params).reduce((p, [k, v]) => p.replace(`$${k}`, v), to);
    const query = new URLSearchParams(
      Object.entries(search).flatMap(([k, v]) => (v === undefined ? [] : [[k, String(v)]])),
    ).toString();
    return (
      <a
        href={`/app${path}${query ? `?${query}` : ''}`}
        aria-label={label}
        onClick={(e) => {
          e.preventDefault();
          if (to === '/admin/interfaces/messages') setSearch(() => search);
        }}
      >
        {children}
      </a>
    );
  },
  useNavigate: () => navigate,
}));
const admin = ['interface.read', 'interface.configure', 'interface.replay', 'interface.content', 'interface.review'];
let user = { userId: 'me', isDemoUser: false, permissions: admin };
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => user,
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } }),
}));

const connection = aCadConnection({ status: 'Live', name: 'County dispatch' });
const group = (change: Partial<MessageGroup> = {}): MessageGroup => ({
  connectionId: connection.id,
  connectionName: 'County dispatch',
  testMode: false,
  outcome: 'Held',
  heldCause: 'UnmatchedCode',
  reasonKey: '0123456789abcdef',
  reason: 'Officer: a code has no answer yet.',
  messages: 23,
  oldestUtc: '2026-12-21T15:00:00',
  newestUtc: '2026-12-21T18:00:00',
  isKept: true,
  canProcessAgain: 23,
  whyNot: null,
  retrying: 0,
  late: 0,
  sentBack: 0,
  ...change,
});
const item = (change: Partial<MessageItem> = {}): MessageItem => ({
  id: '0f0f0f0f-0000-4000-8000-0000000000a1',
  connectionId: connection.id,
  connectionName: 'County dispatch',
  messageTypeKey: 'call-for-service',
  messageType: 'Call for service',
  testMode: false,
  receivedUtc: '2026-12-21T18:00:00',
  batchPosition: 4,
  outcome: 'Held',
  heldCause: 'UnmatchedCode',
  reason: 'Officer: a code has no answer yet.',
  tries: 1,
  nextAttemptUtc: null,
  retrying: false,
  callId: null,
  callNumber: null,
  recordWithheld: false,
  ...change,
});
const message = (change: Partial<Message> = {}, of: Partial<MessageItem> = {}): Message => ({
  message: item(of),
  handedInBy: 'Sam Ruiz',
  summary: '5 of 20 fields filled',
  processedUtc: '2026-12-21T18:00:05',
  contentKeptUntilUtc: '2027-03-21T18:00:00',
  duplicateOfMessageId: null,
  processAgainUtc: null,
  processAgainBy: null,
  processAgainRefusal: null,
  contentRefusal: null,
  tries: [
    {
      number: 1,
      startedUtc: '2026-12-21T18:00:01',
      endedUtc: '2026-12-21T18:00:05',
      result: 'Held',
      reason: 'Officer: a code has no answer yet.',
      mappingVersion: 3,
    },
  ],
  ...change,
});

let groups: MessageGroup[][] = [];
let items: MessageItem[] = [];
let opened: Message;
let deliveries: Deliveries;
let stateReports: StateReports;
let recordCallsLeftOut = false;
const get = vi.fn();
const post = vi.fn();
const traffic = vi.fn();
const breaks = vi.fn();
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init: { params?: { path?: { id?: string }; query?: unknown } }) => {
      get(path, init.params);
      const answer = (data: unknown) => Promise.resolve({ data });
      if (path.endsWith('/groups')) return answer(groups.length > 1 ? groups.shift() : groups[0]);
      if (path.endsWith('/interfaces/deliveries')) return answer(deliveries);
      if (path.endsWith('/interfaces/state-reports')) return answer(stateReports);
      if (path.endsWith('/content'))
        return answer({ messageId: item().id, itemCount: 1, callId: null, items: content });
      if (path.endsWith('/messages/{id}')) return answer(opened);
      if (path.endsWith('/interfaces/messages'))
        return answer({ items, totalCount: items.length, pageNumber: 1, pageSize: 50, days: 90, recordCallsLeftOut });
      if (path.endsWith('/acceptance/batches/{batchId}')) return answer(aBatch({ origin: 'ProcessedAgain', size: 23 }));
      if (path.endsWith('/traffic')) return answer(traffic(init.params?.query));
      if (path.endsWith('/numbering-breaks')) return answer(breaks(init.params?.query));
      if (path.endsWith('/connections/{id}')) return answer(connection);
      return answer([connection]);
    },
    POST: async (path: string, init: { body?: unknown }) => ({ data: (await post(path, init.body)) as unknown }),
  },
}));
const content = [
  [
    { name: 'Badge', value: '777', shortened: false },
    { name: 'Remarks', value: null, shortened: false },
  ],
];

const { MessagesScreen } = await import('./MessagesScreen');
const { TrafficScreen } = await import('./TrafficScreen');
const { messagesSearch, trafficSearch } = await import('./listSearch');
const { batchPolls } = await import('./fileImportQueries');
const { everyDay } = await import('./traffic');

function Host({ start, children }: { start: Search; children: (search: Search) => ReactNode }) {
  const [search, set] = useState(start);
  useEffect(() => {
    setSearch = set;
  }, []);
  return children(search);
}
const mount = (start: Search, children: (search: Search) => ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Host start={start}>{children}</Host>
    </QueryClientProvider>,
  );
const monitor = (start: MessagesSearch = {}) => mount(start, (search) => <MessagesScreen search={search} />);
const reads = (path: string) => get.mock.calls.filter(([p]) => (p as string).endsWith(path)).length;

beforeEach(() => {
  user = { userId: 'me', isDemoUser: false, permissions: admin };
  groups = [[group()]];
  items = [item()];
  opened = message();
  deliveries = { connections: [], courtOrdersLeftOut: false, mayListRecords: true, allHeldUpSinceUtc: null };
  stateReports = { unfinished: [], moreUnfinished: 0, lastSent: null, pastDueMonths: [] };
  recordCallsLeftOut = false;
  vi.clearAllMocks();
});
afterEach(() => vi.useRealTimers());

it('says that nothing waits only to who is told of every call', async () => {
  groups = [[]];
  const { unmount } = monitor();
  expect(await screen.findByText('Nothing that came in is held, failed or waiting.')).toBeInTheDocument();
  unmount();
  recordCallsLeftOut = true;
  monitor();
  expect(
    await screen.findByText('Nothing that came in is held or failed, and nothing you are told of waits.'),
  ).toBeInTheDocument();
  expect(screen.queryByText(/held, failed or waiting/)).toBeNull();
});

it('says one cause once, with how many it holds up and where to put it right', async () => {
  groups = [
    [
      group({
        outcome: 'Failed',
        heldCause: null,
        reasonKey: 'b'.repeat(16),
        messages: 1,
        isKept: false,
        canProcessAgain: 0,
      }),
      group(),
      group({ outcome: 'Waiting', heldCause: null, reasonKey: null, reason: null, messages: 40, retrying: 2, late: 3 }),
    ],
  ];
  const { container } = monitor();
  const cards = within(await screen.findByRole('region', { name: 'Needs attention' }));
  expect((await cards.findAllByRole('heading', { level: 3 })).map((h) => h.textContent)).toEqual([
    '1 message failed because of a problem on our side',
    '23 messages held: a code nobody has matched',
    '40 messages waiting',
  ]);
  const [failed, held, waiting] = cards.getAllByRole('listitem') as [HTMLElement, HTMLElement, HTMLElement];
  expect(failed).toHaveTextContent('What they carried is no longer kept.');
  expect(failed).toHaveTextContent('Ask the other system to send them again.');
  expect(failed).not.toHaveTextContent('Process them again.');
  expect(within(failed).queryByRole('button', { name: /^Process/ })).toBeNull();
  expect(held).toHaveTextContent('Match the codes, then process them again.');
  expect(within(held).getByRole('link', { name: 'Match codes' })).toHaveAttribute(
    'href',
    `/app/admin/interfaces/connections/${connection.id}/codes`,
  );
  expect(waiting).toHaveTextContent('2 met a problem on our side.');
  expect(waiting).toHaveTextContent('3 should have been worked through by now.');
  expect((await axe(container)).violations).toEqual([]);
});

it('processes a cause again once it is confirmed, and says how many ended the same way', async () => {
  const waiting = group({
    outcome: 'Waiting',
    heldCause: null,
    reasonKey: null,
    reason: null,
    messages: 23,
    sentBack: 23,
  });
  // Others came in meanwhile and still wait: what was sent back is through all the same.
  const others = { ...waiting, messages: 9, sentBack: 0 };
  groups = [[group()], [waiting], [waiting], [others, group({ messages: 2, canProcessAgain: 2 })]];
  post.mockResolvedValue({ messages: 23, left: 4, acceptanceBatchId: aBatch().id });
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const press = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  monitor();
  await press.click(await screen.findByRole('button', { name: 'Process 23 again' }));
  const dialog = await screen.findByRole('alertdialog', { name: 'Process 23 messages again?' });
  expect(post).not.toHaveBeenCalled();
  await press.click(within(dialog).getByRole('button', { name: 'Process again' }));
  expect(await screen.findByText(/^23 messages are being processed again\. 4 more are left/)).toBeInTheDocument();
  expect(post).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/messages/process-again', {
    connectionId: connection.id,
    outcome: 'Held',
    heldCause: 'UnmatchedCode',
    reasonKey: '0123456789abcdef',
  });
  await act(() => vi.advanceTimersByTimeAsync(4_500));
  expect(await screen.findByText('They have been worked through.')).toBeInTheDocument();
  expect(screen.getByText('2 messages with this cause are left.')).toBeInTheDocument();
  // What they would change is one batch, whose count is confirmed where they were sent back.
  expect(await screen.findByRole('heading', { name: '23 messages processed again' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Accept 40 draft reports and 1 correction' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: '9 messages waiting' })).toBeInTheDocument();
  // Nothing is asked again after that.
  const before = reads('/groups');
  await act(() => vi.advanceTimersByTimeAsync(20_000));
  expect(reads('/groups')).toBe(before);
});

it('says so when a problem on our side met what was sent back', async () => {
  const retrying = { outcome: 'Waiting', heldCause: null, reasonKey: null, reason: null, retrying: 1 } as const;
  groups = [[group()], [group({ ...retrying, messages: 1 })]];
  post.mockResolvedValue({ messages: 1, left: 0 });
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const press = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  monitor();
  await press.click(await screen.findByRole('button', { name: 'Process 23 again' }));
  await press.click(await screen.findByRole('button', { name: 'Process again' }));
  await screen.findByText('1 message is being processed again.');
  await act(() => vi.advanceTimersByTimeAsync(2_500));
  expect(await screen.findByText('They have been tried.')).toBeInTheDocument();
  expect(
    screen.getByText('1 message met a problem on our side and is tried again later. None is left with this cause.'),
  ).toBeInTheDocument();
});

it('stops looking after a while, and when the page is left', async () => {
  const waiting = group({ outcome: 'Waiting', heldCause: null, reasonKey: null, reason: null, sentBack: 1 });
  groups = [[group()], [waiting]];
  post.mockResolvedValue({ messages: 1, left: 0 });
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const press = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  const send = async () => {
    await press.click(await screen.findByRole('button', { name: 'Process 23 again' }));
    await press.click(await screen.findByRole('button', { name: 'Process again' }));
    await screen.findByText('1 message is being processed again.');
  };
  const first = monitor();
  await send();
  await act(() => vi.advanceTimersByTimeAsync((batchPolls + 1) * 2_000));
  expect(screen.getByText('They are still going through.')).toBeInTheDocument();
  first.unmount();

  groups = [[group()], [waiting]];
  const second = monitor();
  await send();
  second.unmount();
  const before = reads('/groups');
  await act(() => vi.advanceTimersByTimeAsync(10_000));
  expect(reads('/groups')).toBe(before);
}, 20_000);

it('shows the refusal in the server’s words, and lets the person try again', async () => {
  post.mockRejectedValue(
    new ApiProblem(422, {
      code: 'interface.message.connection',
      detail: 'The connection is paused. Turn it on first.',
    }),
  );
  monitor();
  await userEvent.click(await screen.findByRole('button', { name: 'Process 23 again' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Process again' }));
  expect(await screen.findByText('The connection is paused. Turn it on first.')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Process 23 again' })).toBeEnabled();
});

it('offers no change to a reader', async () => {
  user = { ...user, permissions: ['interface.read'] };
  opened = message({ contentRefusal: 'Opening what a message carried takes the permission interface.content.' });
  monitor({ item: item().id });
  const drawer = await screen.findByRole('dialog', { name: 'Call for service message' });
  expect(drawer).toHaveTextContent('Opening what a message carried takes the permission interface.content.');
  expect(within(drawer).queryByRole('button', { name: /Process|Show/ })).toBeNull();
  expect(within(drawer).getByRole('link', { name: 'See the codes' })).toBeInTheDocument();
  await userEvent.click(within(drawer).getByRole('button', { name: 'Close the message' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  expect(screen.queryByRole('button', { name: /^Process/ })).toBeNull();
});

it('takes a day typed digit by digit, and asks for none before it is whole', async () => {
  monitor();
  const day = await screen.findByLabelText('Received on');
  // The box gives a whole date from the year's first digit on.
  for (const value of ['0002-12-05', '0020-12-05', '0202-12-05']) fireEvent.change(day, { target: { value } });
  expect(day).toHaveValue('0202-12-05');
  expect(navigate).not.toHaveBeenCalled();
  fireEvent.change(day, { target: { value: '2026-12-05' } });
  await waitFor(() =>
    expect(get).toHaveBeenCalledWith(
      '/api/v1/interfaces/messages',
      expect.objectContaining({ query: expect.objectContaining({ day: '2026-12-05' }) as unknown }),
    ),
  );
  expect(navigate).toHaveBeenCalledTimes(1);
  await userEvent.clear(day);
  expect(day).toHaveValue('');
  expect(navigate).toHaveBeenCalledTimes(2);
});

it('narrows the list to a cause, and lets it go', async () => {
  monitor();
  await userEvent.click(await screen.findByRole('button', { name: /^See the messages:/ }));
  expect(await screen.findByText('Only one cause: Officer: a code has no answer yet.')).toBeInTheDocument();
  expect(get).toHaveBeenCalledWith(
    '/api/v1/interfaces/messages',
    expect.objectContaining({
      query: {
        connectionId: connection.id,
        view: 'NeedsPerson',
        outcome: 'Held',
        heldCause: 'UnmatchedCode',
        reasonKey: '0123456789abcdef',
        page: 1,
        pageSize: 50,
      },
    }),
  );
  await userEvent.click(screen.getByRole('button', { name: 'Show them all' }));
  await waitFor(() => expect(screen.queryByText(/^Only one cause/)).toBeNull());
});

it('opens a message with what happened, how it came and its tries, and names no call the reader may not see', async () => {
  items = [item({ outcome: 'Stored', heldCause: null, reason: null, recordWithheld: true })];
  opened = message({}, { outcome: 'Stored', heldCause: null, reason: null, recordWithheld: true });
  monitor({ view: 'Done' });
  await userEvent.click(await screen.findByRole('link', { name: /12:00.*no\. 4$/ }));
  const drawer = await screen.findByRole('dialog');
  expect(drawer).toHaveTextContent('It added a call, or brought one up to date.');
  expect(drawer).toHaveTextContent('CallOne you may not see');
  expect(drawer).toHaveTextContent('FromSam Ruiz');
  expect(within(drawer).getByRole('listitem')).toHaveTextContent('with version 3 of the field matching');
  expect(within(drawer).queryByRole('button', { name: 'Process again' })).toBeNull();
  expect((await axe(drawer)).violations).toEqual([]);
});

it('says of a custody status that it was read, and never whether an arrest took it', async () => {
  const custody = { messageTypeKey: 'custody-status', messageType: 'Custody status', heldCause: null, reason: null };
  items = [item({ ...custody, outcome: 'Stored' })];
  opened = message(
    { tries: message().tries.map((t) => ({ ...t, result: 'Stored' as const, mappingVersion: null })) },
    { ...custody, outcome: 'Stored' },
  );
  const { unmount } = monitor({ view: 'Done' });
  expect(await screen.findByText('Read')).toBeInTheDocument();
  await userEvent.click(await screen.findByRole('link', { name: /12:00.*no\. 4$/ }));
  const drawer = await screen.findByRole('dialog');
  expect(drawer).toHaveTextContent('Anything new in it that could be used is on the page of the arrest it names.');
  expect(within(drawer).getByRole('listitem')).toHaveTextContent('Read');
  expect(document.body).not.toHaveTextContent(/added|call, or/i);
  unmount();

  opened = message({}, { ...custody, outcome: 'Duplicate' });
  monitor({ item: item().id });
  expect(await screen.findByText('It repeats a message received before.')).toBeInTheDocument();
});

it('sends nobody to match fields, or to process again, what only the other system can send again', async () => {
  // A jail's custody status: never matched and never kept. The connection is paused, which is not why it cannot be processed.
  groups = [
    [group({ heldCause: 'ValueNotRead', isKept: false, canProcessAgain: 0, whyNot: 'The connection is paused.' })],
  ];
  opened = message(
    {
      contentKeptUntilUtc: null,
      processAgainRefusal: 'What it carried is no longer kept. Ask the other system to send it again.',
    },
    { heldCause: 'ValueNotRead' },
  );
  const { unmount } = monitor();
  const cards = within(await screen.findByRole('region', { name: 'Needs attention' }));
  const card = await cards.findByRole('listitem');
  expect(card).toHaveTextContent('Ask the other system to correct them and send them again.');
  expect(card).toHaveTextContent('They cannot be processed again. What they carried is no longer kept.');
  expect(within(card).queryByRole('link', { name: /fields/ })).toBeNull();
  unmount();

  monitor({ item: item().id });
  const drawer = await screen.findByRole('dialog');
  expect(await within(drawer).findByText('Ask the other system to correct it and send it again.')).toBeInTheDocument();
  expect(
    within(drawer).getByText('It cannot be processed again. What it carried is no longer kept.'),
  ).toBeInTheDocument();
  expect(within(drawer).queryByRole('link', { name: /fields/ })).toBeNull();
  expect(within(drawer).queryByRole('button', { name: 'Process again' })).toBeNull();
});

it('processes one message again from its own page', async () => {
  post.mockResolvedValue(undefined);
  monitor({ item: item().id });
  const drawer = await screen.findByRole('dialog');
  expect(await within(drawer).findByText('Match the codes, then process it again.')).toBeInTheDocument();
  opened = message(
    { processAgainRefusal: 'Only a message that is held or failed can be processed again.' },
    { outcome: 'Waiting', heldCause: null, reason: null },
  );
  await userEvent.click(await within(drawer).findByRole('button', { name: 'Process again' }));
  expect(post).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/messages/{id}/process-again', undefined);
  expect(await within(drawer).findByText('It waits to be worked through.')).toBeInTheDocument();
  await waitFor(() =>
    expect(document.activeElement).toBe(within(drawer).getByRole('region', { name: 'What happened' })),
  );
});

it('puts the focus on the list when the row the message was opened from has left it', async () => {
  post.mockResolvedValue(undefined);
  monitor();
  await userEvent.click(await screen.findByRole('link', { name: /no\. 4$/ }));
  const drawer = await screen.findByRole('dialog');
  items = [];
  opened = message({}, { outcome: 'Waiting', heldCause: null, reason: null });
  await userEvent.click(await within(drawer).findByRole('button', { name: 'Process again' }));
  await waitFor(() => expect(screen.queryByRole('link', { name: /no\. 4$/, hidden: true })).toBeNull());
  await userEvent.click(within(drawer).getByRole('button', { name: 'Close the message' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  await waitFor(() => expect(screen.getByRole('region', { name: 'The messages' })).toHaveFocus());
});

it('follows one message to its own end, whatever else waits', async () => {
  groups = [[group({ outcome: 'Waiting', heldCause: null, reasonKey: null, reason: null, sentBack: 5 })]];
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const press = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  post.mockResolvedValue(undefined);
  monitor({ item: item().id });
  const drawer = await screen.findByRole('dialog');
  await within(drawer).findByRole('button', { name: 'Process again' });
  opened = message({}, { outcome: 'Waiting', heldCause: null, reason: null });
  await press.click(within(drawer).getByRole('button', { name: 'Process again' }));
  await act(() => vi.advanceTimersByTimeAsync(2_500));
  await press.click(within(drawer).getByRole('button', { name: 'Close the message' }));
  expect(await screen.findByText('The message is being processed again.')).toBeInTheDocument();
  opened = message({}, { outcome: 'Stored', heldCause: null, reason: null });
  await act(() => vi.advanceTimersByTimeAsync(2_500));
  expect(await screen.findByText('The message has been worked through.')).toBeInTheDocument();
  expect(screen.getByText('It added a call, or brought one up to date.')).toBeInTheDocument();
});

it('tells a message that waits for its twin from one that met a problem on our side', async () => {
  const waits = { outcome: 'Waiting', heldCause: null, reason: null, nextAttemptUtc: '2026-12-21T18:05:00' } as const;
  opened = message({}, { ...waits, tries: 0 });
  const first = monitor({ item: item().id });
  expect(await screen.findByText('It waits for an earlier message that carries the same.')).toBeInTheDocument();
  first.unmount();
  opened = message({}, { ...waits, retrying: true });
  monitor({ item: item().id });
  expect(await screen.findByText(/^A problem on our side stopped the last try\./)).toBeInTheDocument();
});

it('asks for no more than go at once, and says how many are left', async () => {
  groups = [[group({ messages: 7_000, canProcessAgain: 7_000 })]];
  monitor();
  await userEvent.click(await screen.findByRole('button', { name: 'Process 5,000 again' }));
  const dialog = await screen.findByRole('alertdialog', { name: 'Process 5,000 messages again?' });
  expect(dialog).toHaveTextContent('5,000 go at once. Those left for the next time: 2,000.');
});

it('reads a message again when processing it was refused, so the button does not stay', async () => {
  monitor({ item: item().id });
  const drawer = await screen.findByRole('dialog');
  const button = await within(drawer).findByRole('button', { name: 'Process again' });
  opened = message({ processAgainRefusal: 'x' }, { outcome: 'Stored', heldCause: null, reason: null });
  post.mockRejectedValue(new ApiProblem(422, { code: 'x', detail: 'Someone else has processed it already.' }));
  await userEvent.click(button);
  expect(await within(drawer).findByText('Someone else has processed it already.')).toBeInTheDocument();
  await waitFor(() => expect(within(drawer).queryByRole('button', { name: 'Process again' })).toBeNull());
});

it('reads what it carried only when asked, once, and again only after it was hidden', async () => {
  monitor({ item: item().id });
  const show = await screen.findByRole('button', { name: 'Show what it carried' });
  expect(reads('/content')).toBe(0);
  await userEvent.click(show);
  expect(await screen.findByText('777')).toBeInTheDocument();
  expect(screen.getByText('Empty')).toBeInTheDocument();
  // Coming back to the window reads nothing again: each opening is recorded.
  await act(async () => {
    window.dispatchEvent(new Event('visibilitychange'));
    await Promise.resolve();
  });
  expect(reads('/content')).toBe(1);
  await userEvent.click(screen.getByRole('button', { name: 'Hide what it carried' }));
  expect(screen.queryByText('777')).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Show what it carried' }));
  await screen.findByText('777');
  expect(reads('/content')).toBe(2);
});

describe('messages by day', () => {
  const row = {
    hourStartUtc: null,
    messageType: 'Call for service',
    received: 3,
    used: 2,
    nothingNew: 0,
    held: 1,
    failed: 0,
    waiting: 0,
  };
  const days = (start: TrafficSearch) =>
    mount(start, (search) => <TrafficScreen connectionId={connection.id} search={search} />);

  it('lists a day without a message, and none that has not come', () => {
    const lines = everyDay([{ ...row, day: '2026-02-28' }], '2026-02-27', '2026-03-05', '2026-03-01');
    expect(lines.map((l) => [l.day, l.messageType, l.received])).toEqual([
      ['2026-03-01', null, 0],
      ['2026-02-28', 'Call for service', 3],
      ['2026-02-27', null, 0],
    ]);
  });

  it('counts the days asked for, and links a day to its messages', async () => {
    traffic.mockReturnValue({
      testMode: false,
      from: '',
      to: '',
      listedFrom: '2025-10-01',
      rows: [{ ...row, day: '2026-01-05' }],
    });
    const { container } = days({ from: '2026-01-04', to: '2026-01-05' });
    expect(await screen.findByText('3 messages received')).toBeInTheDocument();
    expect(screen.getByText('None received')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'See the messages of Jan 5, 2026' })).toHaveAttribute(
      'href',
      `/app/admin/interfaces/messages?connection=${connection.id}&view=All&day=2026-01-05`,
    );
    expect(traffic).toHaveBeenCalledWith({ from: '2026-01-04', to: '2026-01-05', byHour: false });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('links no day the list of messages does not reach, and says what a test does', async () => {
    traffic.mockReturnValue({
      testMode: true,
      from: '',
      to: '',
      listedFrom: '2026-01-05',
      rows: [
        { ...row, day: '2026-01-04' },
        { ...row, day: '2026-01-05' },
      ],
    });
    days({ from: '2026-01-04', to: '2026-01-05' });
    expect(await screen.findByText('3 test messages received')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'See the messages of Jan 5, 2026' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'See the messages of Jan 4, 2026' })).toBeNull();
    // Some of its messages are deleted already: no count of it is true.
    expect(screen.getByText('No longer kept')).toBeInTheDocument();
  });

  it('does not say that none came on a day whose test messages are deleted', async () => {
    traffic.mockReturnValue({
      testMode: true,
      from: '',
      to: '',
      listedFrom: '2026-01-05',
      rows: [],
    });
    days({ from: '2026-01-04', to: '2026-01-05' });
    expect(await screen.findByText('No longer kept')).toBeInTheDocument();
    expect(screen.getAllByText('None received')).toHaveLength(1);
  });

  it('shows one day by the hour', async () => {
    traffic.mockReturnValue({
      testMode: false,
      from: '',
      to: '',
      listedFrom: '2025-10-01',
      rows: [{ ...row, day: '2026-01-05', hourStartUtc: '2026-01-05T15:00:00' }],
    });
    days({ from: '2026-01-05', to: '2026-01-05' });
    await userEvent.click(await screen.findByRole('button', { name: 'Show it by the hour' }));
    expect(await screen.findByRole('grid', { name: 'Messages by hour' })).toHaveTextContent('09:00');
    expect(traffic).toHaveBeenLastCalledWith({ from: '2026-01-05', to: '2026-01-05', byHour: true });
  });

  it('refuses more days than the server counts at once', async () => {
    traffic.mockReturnValue({ testMode: false, from: '', to: '', listedFrom: '2025-10-01', rows: [] });
    days({ from: '2026-01-01', to: '2026-01-05' });
    const from = await screen.findByLabelText('From');
    await userEvent.clear(from);
    await userEvent.type(from, '2025-11-01');
    await userEvent.click(screen.getByRole('button', { name: 'Show these days' }));
    expect(screen.getByText('Choose at most 31 days.')).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
  });

  it('tells who may not know of court orders what is left out of the counts', async () => {
    traffic.mockReturnValue({
      testMode: false,
      from: '',
      to: '',
      listedFrom: '2025-10-01',
      rows: [],
      recordCallsLeftOut: true,
    });
    days({ from: '2026-01-05', to: '2026-01-05' });
    expect(
      await screen.findByText(/is neither listed nor counted here unless it is held or failed/),
    ).toBeInTheDocument();
  });

  it('checks the call numbers only when asked', async () => {
    traffic.mockReturnValue({ testMode: false, from: '', to: '', listedFrom: '2025-10-01', rows: [] });
    breaks.mockReturnValue({
      breaks: [
        { firstMissing: '26-0003', lastMissing: '26-0003', missing: 1 },
        { firstMissing: '26-0007', lastMissing: '26-0009', missing: 3 },
      ],
      more: false,
    });
    days({ from: '2026-01-05', to: '2026-01-05' });
    const check = await screen.findByRole('button', { name: 'Check the call numbers' });
    expect(breaks).not.toHaveBeenCalled();
    await userEvent.click(check);
    expect((await screen.findAllByRole('listitem')).map((l) => l.textContent)).toEqual([
      '26-0003 is missing',
      '26-0007 to 26-0009: 3 are missing',
    ]);
    expect(breaks).toHaveBeenCalledTimes(1);
  });

  it('does not offer the check without interface.review', async () => {
    user = { ...user, permissions: ['interface.read'] };
    traffic.mockReturnValue({ testMode: false, from: '', to: '', listedFrom: '2025-10-01', rows: [] });
    days({});
    await screen.findByText('0 messages received');
    expect(screen.queryByRole('button', { name: 'Check the call numbers' })).toBeNull();
  });
});

it('drops an address that is no search of the monitor', () => {
  expect(
    messagesSearch.parse({
      connection: 'x',
      view: 'Nope',
      outcome: 'Stored',
      cause: 'None',
      reason: 'Zed',
      day: '2026-02-30',
      page: 0,
      size: 3,
      item: 4,
    }),
  ).toEqual({});
  const good = {
    view: 'All',
    outcome: 'Held',
    cause: 'Unreadable',
    reason: '0123456789abcdef',
    day: '2026-02-28',
    page: 2,
    size: 50,
  };
  expect(messagesSearch.parse(good)).toEqual(good);
  expect(trafficSearch.parse({ from: '2026-13-01', to: 5, hours: 'yes' })).toEqual({});
});

const delivery = (change: Partial<Delivery> = {}): Delivery => ({
  connectionId: connection.id,
  connectionName: 'County jail',
  status: 'Live',
  problem: null,
  waiting: 0,
  late: 0,
  failures: [],
  lastSentUtc: '2026-12-21T18:00:00',
  sendAgainRefusal: null,
  needs: [],
  ...change,
});
const refused = {
  cause: 'RecordRefused' as const,
  label: 'The other system refused the record',
  reason: 'Not one of our codes.',
  reasonKey: 'aaaaaaaaaaaaaaaa',
  records: 2,
  firstUtc: '2026-12-21T15:00:00',
  lastUtc: '2026-12-21T16:00:00',
};
const sendingSection = () => screen.findByRole('region', { name: 'Sent to other systems' });

it('says nothing of sending to an agency that sends nothing by a rule', async () => {
  monitor();
  await screen.findByRole('heading', { name: 'Needs attention' });
  await waitFor(() => expect(reads('/interfaces/deliveries')).toBe(1));
  expect(screen.queryByRole('region', { name: 'Sent to other systems' })).toBeNull();
});

it('shows a system that is not answering, what waits for it and what could not be sent, without a word of which records', async () => {
  deliveries.connections = [
    delivery({
      problem: {
        cause: 'NoAnswer',
        label: 'The other system is not answering',
        sinceUtc: '2026-12-21T15:00:00',
        failuresInRow: 4,
        nextTryUtc: '2026-12-21T18:30:00',
      },
      waiting: 7,
      failures: [refused],
    }),
  ];
  const { container } = monitor();
  const section = await sendingSection();
  expect(section).toHaveTextContent(
    'The other system is not answering, since Dec 21, 2026, 09:00 CST. Its records wait',
  );
  expect(section).toHaveTextContent('one is sent after Dec 21, 2026, 12:30 CST');
  expect(section).toHaveTextContent('7 records wait to be sent.');
  expect(section).toHaveTextContent('2 records could not be sent: the other system refused the record.');
  expect(section).toHaveTextContent('One that changes is sent again by itself.');
  expect(section).toHaveTextContent('Not one of our codes.');
  expect(section).not.toHaveTextContent('court order');
  expect((await axe(container)).violations).toEqual([]);
});

it('tells who may not know of court orders of a system that is not answering, and neither what waits nor when one goes', async () => {
  const problem = {
    cause: 'NoAnswer',
    label: 'The other system is not answering',
    sinceUtc: '2026-12-21T15:00:00',
    failuresInRow: null,
    nextTryUtc: null,
  } as const;
  deliveries = {
    connections: [delivery({ problem, waiting: null })],
    courtOrdersLeftOut: true,
    mayListRecords: false,
    allHeldUpSinceUtc: null,
  };
  const first = monitor();
  expect(await sendingSection()).toHaveTextContent(
    'since Dec 21, 2026, 09:00 CST. Its records wait, and one is sent from time to time to see whether it takes them again.',
  );
  first.unmount();

  // To who may know: nothing is left that would go out to see.
  deliveries = {
    connections: [
      delivery({ problem: { ...problem, failuresInRow: 3, nextTryUtc: '2026-12-21T18:30:00' }, waiting: 0 }),
    ],
    courtOrdersLeftOut: false,
    mayListRecords: true,
    allHeldUpSinceUtc: null,
  };
  monitor();
  const section = await sendingSection();
  expect(section).toHaveTextContent(
    'Nothing waits for it now. The next record to go shows whether it takes them again.',
  );
  expect(section).not.toHaveTextContent('12:30');
});

it('does not mark a paused connection as trouble for what its other system did last', async () => {
  const problem = {
    cause: 'NoAnswer',
    label: 'The other system is not answering',
    sinceUtc: '2026-12-21T15:00:00',
    failuresInRow: 4,
    nextTryUtc: '2026-12-21T18:30:00',
  } as const;
  expect(needsAttention(delivery({ problem }))).toBe(true);
  expect(needsAttention(delivery({ problem, status: 'Paused' }))).toBe(false);
  expect(needsAttention(delivery({ problem, status: 'Paused', failures: [refused] }))).toBe(true);
});

it('tells who may not know of court orders that it is not everything, and nothing of how many wait', async () => {
  deliveries = {
    connections: [delivery({ waiting: null })],
    courtOrdersLeftOut: true,
    mayListRecords: false,
    allHeldUpSinceUtc: null,
  };
  monitor();
  const section = await sendingSection();
  expect(section).toHaveTextContent(
    'Records under a court order are not all told of here, whether or not there are any',
  );
  expect(section).not.toHaveTextContent('wait');
  expect(section).not.toHaveTextContent(/\b\d+ records?\b/);
});

it('says that nothing goes to anyone while the check after a restore has not ended well', async () => {
  deliveries = { ...deliveries, connections: [delivery({ waiting: 2 })], allHeldUpSinceUtc: '2026-12-21T15:00:00' };
  monitor();
  const section = await sendingSection();
  expect(section).toHaveTextContent('Nothing is sent to any system now, since Dec 21, 2026, 09:00 CST');
  expect(section).toHaveTextContent('goes by itself once it has');
  // Every start of the server holds sending until the check has ended, so it is not said that a backup was restored.
  expect(section).toHaveTextContent('Each time the server starts, it checks');
});

it('leads who may be told of court orders to the records, and sends some days again', async () => {
  deliveries.connections = [delivery({ waiting: 1, failures: [refused] })];
  post.mockResolvedValue({ records: 4, left: 0 });
  monitor();
  const section = await sendingSection();
  expect(within(section).getByRole('link', { name: 'Which records wait for County jail' })).toHaveAttribute(
    'href',
    `/app/admin/interfaces/connections/${connection.id}/records?view=Waiting`,
  );
  expect(within(section).getByRole('link', { name: /Which records could not be sent/ })).toHaveAttribute(
    'href',
    `/app/admin/interfaces/connections/${connection.id}/records?cause=RecordRefused&reason=aaaaaaaaaaaaaaaa`,
  );

  await userEvent.click(within(section).getByRole('button', { name: 'Send a period again to County jail' }));
  const dialog = await screen.findByRole('dialog', { name: 'Send a period again' });
  const send = within(dialog).getByRole('button', { name: 'Send again' });
  await userEvent.click(send);
  expect(dialog).toHaveTextContent('Enter the first day.');
  await waitFor(() => expect(within(dialog).getByLabelText(/^From/)).toHaveFocus());
  fireEvent.change(within(dialog).getByLabelText(/^From/), { target: { value: '2026-11-01' } });
  fireEvent.change(within(dialog).getByLabelText(/^To/), { target: { value: '2026-12-02' } });
  expect(dialog).toHaveTextContent('Choose 31 days at most.');
  await userEvent.click(send);
  expect(post).not.toHaveBeenCalled();
  fireEvent.change(within(dialog).getByLabelText(/^To/), { target: { value: '2026-12-01' } });
  await userEvent.click(within(dialog).getByText('Also the ones they already have'));
  await userEvent.click(send);
  expect(await within(section).findByText('4 records of these days are looked at again.')).toBeInTheDocument();
  expect(post).toHaveBeenCalledWith('/api/v1/interfaces/connections/{id}/send-again/period', {
    from: '2026-11-01',
    to: '2026-12-01',
    alsoWhatTheyHave: true,
  });
});

it('offers neither the records nor a period to who may not know of court orders', async () => {
  deliveries = {
    ...deliveries,
    connections: [delivery({ waiting: null, failures: [refused] })],
    courtOrdersLeftOut: true,
    mayListRecords: false,
  };
  monitor();
  const section = await sendingSection();
  expect(within(section).getByRole('button', { name: /^Send 2 again/ })).toBeInTheDocument();
  expect(within(section).queryByRole('link', { name: /Which records/ })).toBeNull();
  expect(within(section).queryByRole('button', { name: /period/ })).toBeNull();
});

it('says that nothing can be sent on a connection that lacks its secret, unless it is paused', async () => {
  const needs = ['its signing secret has expired, and a new one must be stored'];
  const problem = {
    cause: 'CredentialRefused',
    label: 'The other system refused our credential',
    sinceUtc: '2026-12-21T15:00:00',
    failuresInRow: 4,
    nextTryUtc: '2026-12-21T18:30:00',
  } as const;
  deliveries.connections = [delivery({ needs, problem, waiting: 2 })];
  const { unmount } = monitor();
  const section = await sendingSection();
  expect(section).toHaveTextContent(
    'Nothing can be sent now: its signing secret has expired, and a new one must be stored.',
  );
  expect(section).toHaveTextContent('The other system refused our credential, since');
  expect(section).not.toHaveTextContent('one is sent');
  unmount();
  deliveries.connections = [delivery({ needs, status: 'Paused' })];
  monitor();
  expect(await sendingSection()).not.toHaveTextContent('Nothing can be sent now');
});

it('sends the records of one failure again once that is confirmed', async () => {
  deliveries.connections = [
    delivery({ failures: [refused, { ...refused, reasonKey: 'b', reason: 'Another.', records: 1 }] }),
  ];
  post.mockResolvedValue({ records: 2, left: 0 });
  monitor();
  await userEvent.click(
    await screen.findByRole('button', { name: 'Send 2 again to County jail: Not one of our codes.' }),
  );
  const dialog = await screen.findByRole('alertdialog', { name: 'Send 2 records again?' });
  expect(post).not.toHaveBeenCalled();
  await userEvent.click(within(dialog).getByRole('button', { name: 'Send again' }));

  expect(await screen.findByText('2 records are to be sent again.')).toBeInTheDocument();
  expect(post).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/connections/{id}/send-again/failed', {
    cause: 'RecordRefused',
    reasonKey: 'aaaaaaaaaaaaaaaa',
  });
  await waitFor(() => expect(reads('/interfaces/deliveries')).toBe(2));
});

it('says why nothing can be sent again, and offers it to nobody who may not', async () => {
  deliveries.connections = [
    delivery({
      status: 'Paused',
      waiting: 3,
      failures: [refused],
      sendAgainRefusal: 'The connection is paused. Turn it on first.',
    }),
  ];
  const first = monitor();
  const section = await sendingSection();
  expect(section).toHaveTextContent('They cannot be sent again now. The connection is paused. Turn it on first.');
  expect(section).not.toHaveTextContent('sent again by itself');
  expect(within(section).queryByRole('button')).toBeNull();
  first.unmount();

  user = { ...user, permissions: ['interface.read'] };
  deliveries.connections = [delivery({ failures: [refused] })];
  monitor();
  expect(within(await sendingSection()).queryByRole('button')).toBeNull();
});

const report = (change: Partial<StateReport> = {}): StateReport => ({
  id: '0f0f0f0f-0000-4000-8000-0000000000d1',
  name: 'November 2026, submission 5',
  step: 'AwaitingState',
  sentOn: '2026-12-03',
  fileTakenUtc: '2026-12-03T15:00:00',
  problem: null,
  reports: null,
  ...change,
});
const stateSection = () => screen.findByRole('region', { name: 'Monthly reports to the state' });

it('says nothing of the reports to the state where there are none, nor on one connection', async () => {
  const { unmount } = monitor();
  await waitFor(() => expect(reads('/interfaces/state-reports')).toBe(1));
  expect(screen.queryByRole('region', { name: 'Monthly reports to the state' })).toBeNull();
  unmount();

  stateReports.lastSent = report();
  monitor({ connection: connection.id });
  await screen.findByRole('heading', { name: 'Needs attention' });
  await waitFor(() => expect(reads('/interfaces/messages')).toBe(2));
  // No connection has them.
  expect(reads('/interfaces/state-reports')).toBe(1);
});

it('says which months are past due and what each unfinished report waits for, and leads only who may open one to it', async () => {
  const noted = report({
    id: '0f0f0f0f-0000-4000-8000-0000000000d2',
    name: 'December 2026, submission 6',
    step: 'NotRecorded',
    sentOn: null,
    fileTakenUtc: '2026-12-21T18:00:00',
  });
  stateReports = {
    unfinished: [noted, report()],
    moreUnfinished: 2,
    lastSent: report(),
    pastDueMonths: ['2026-10', '2026-09', '2026-08', '2026-07', '2026-06'],
  };
  user = { ...user, permissions: ['interface.read'] };
  const { container, unmount } = monitor();
  const told = await stateSection();
  expect(told).toHaveTextContent('Past due: October 2026, September 2026, August 2026 and 2 earlier months.');
  expect(told).toHaveTextContent(
    'December 2026, submission 6: its file was taken out Dec 21, 2026, 12:00 CST, and nobody has recorded that it was sent.',
  );
  expect(told).toHaveTextContent(
    'November 2026, submission 5: sent Dec 3, 2026. The state has not answered all of it yet.',
  );
  expect(told).toHaveTextContent('2 more are not finished either.');
  // The last one sent is among them, so it is not told of twice.
  expect(told).not.toHaveTextContent('The last one that was sent');
  expect(within(told).queryAllByRole('link')).toEqual([]);
  expect((await axe(container)).violations).toEqual([]);
  unmount();

  const reports = { new: 40, changed: 0, deleted: 0, held: 0, noAnswer: 12, rejected: 0, isZeroReport: false };
  stateReports = { unfinished: [report({ reports })], moreUnfinished: 0, lastSent: null, pastDueMonths: [] };
  user = { ...user, permissions: ['interface.read', 'interface.audit', 'nibrs.report'] };
  monitor();
  const known = await stateSection();
  expect(known).toHaveTextContent('The state has not answered 12 of its reports yet.');
  expect(within(known).getByRole('link', { name: 'November 2026, submission 5' })).toHaveAttribute(
    'href',
    `/app/nibrs/submissions/${report().id}`,
  );
  expect(within(known).getByRole('link', { name: 'NIBRS submissions' })).toBeInTheDocument();
  // One that was withdrawn is no longer the last one sent, and has its line there.
  expect(within(known).getByRole('link', { name: 'Reports that were sent' })).toBeInTheDocument();
});

it('says of a report of nothing that the state has not answered it, not how many of its reports', async () => {
  const reports = { new: 0, changed: 0, deleted: 0, held: 0, noAnswer: 1, rejected: 0, isZeroReport: true };
  stateReports.unfinished = [report({ reports })];
  monitor();
  const told = await stateSection();
  expect(told).toHaveTextContent('The state has not answered all of it yet.');
  expect(told).not.toHaveTextContent('of its reports');
});

it('says in one line that all is well with the reports to the state', async () => {
  stateReports.lastSent = report({ step: 'Answered' });
  user = { ...user, permissions: ['interface.read', 'interface.audit'] };
  monitor();
  const told = await stateSection();
  expect(told).toHaveTextContent(
    'The last one that was sent, November 2026, submission 5: sent Dec 3, 2026. The state has answered all of it.',
  );
  expect(
    within(told)
      .getAllByRole('link')
      .map((l) => l.textContent),
  ).toEqual(['Reports that were sent']);
});

it.each([
  ['Preparing', 'its file is being made.'],
  ['NotPrepared', 'its file could not be made, so a person has to make it again. The build stopped.'],
  ['NothingToSend', 'there is nothing in it to send, so a person has to look at it.'],
  ['ToSend', 'its file is made, and waits for a person to send it to the state.'],
] as const)('says of a report at %s what it waits for', async (step, words) => {
  stateReports.unfinished = [
    report({ step, sentOn: null, fileTakenUtc: null, problem: step === 'NotPrepared' ? 'The build stopped.' : null }),
  ];
  monitor();
  const told = await stateSection();
  expect(told).toHaveTextContent(`November 2026, submission 5: ${words}`);
  expect(told).toHaveTextContent('None is recorded as sent now.');
});
