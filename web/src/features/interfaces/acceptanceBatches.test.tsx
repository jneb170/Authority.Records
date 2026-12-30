// What comes to a connection together, with the router and the API replaced (roadmap 1G.0 PR 23, second part): a count is confirmed
// as it was read, by the route of whoever sent it, never while the connection is paused or its acceptance stopped, and looking at one
// the engine is at work on ends; how large one may be unasked; and the agency's second person, which it takes two people to end.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { interfaceKeys, type SecondPerson } from './api';
import { batchTitle, inBoth, type AcceptanceBatch } from './batches';
import { aBatch, theFileRule } from './testConnection';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
}));
let user = { userId: 'me', isDemoUser: false, permissions: ['interface.read', 'interface.review'] };
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => user,
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

let batches: AcceptanceBatch[] = [];
let secondPerson: SecondPerson;
const read = vi.fn();
const post = vi.fn();
const remove = vi.fn();
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string) => {
      read(path);
      const data = path.endsWith('/second-person') ? secondPerson : path.endsWith('{batchId}') ? batches[0] : batches;
      return Promise.resolve({ data });
    },
    POST: async (path: string, init?: { params?: { path: object }; body?: object }) => ({
      data: (await post(path, init?.params?.path, init?.body)) as unknown,
    }),
    DELETE: async (path: string) => ({ data: (await remove(path)) as unknown }),
  },
}));

const { AcceptanceBatches, FollowedBatch } = await import('./AcceptanceBatches');
const { FileRulePart } = await import('./FileRule');
const { SecondPersonNote } = await import('./SecondPersonNote');

const when = (utc: string) => `at ${utc.slice(0, 16)}`;
let client: QueryClient;
const mount = (children: ReactNode) => {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
};
const list = (stopped = false) => mount(<AcceptanceBatches connectionId="c1" stopped={stopped} when={when} />);
const card = async (name: string) => (await screen.findByRole('heading', { name })).closest('li') as HTMLElement;

beforeEach(() => {
  user = { userId: 'me', isDemoUser: false, permissions: ['interface.read', 'interface.review'] };
  batches = [];
  secondPerson = { required: true, endProposal: null };
  vi.clearAllMocks();
  post.mockResolvedValue(undefined);
});
afterEach(() => vi.useRealTimers());

describe('what came together', () => {
  it('names the count before it is confirmed, sends the one that was read, and shows how far it has come', async () => {
    batches = [aBatch()];
    const { container } = list();
    const file = await card('A file of 45 records');
    expect(within(file).getByRole('status')).toHaveTextContent('Waits for someone to confirm the count');
    expect(file).toHaveTextContent('40 draft reports and 1 correction can be accepted automatically.');
    expect(file).toHaveTextContent('4 are left to a person: Incoming review has those that still need an answer.');
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(within(file).getByRole('button', { name: 'Accept 40 draft reports and 1 correction' }));
    const question = await screen.findByRole('alertdialog', {
      name: 'Accept 40 draft reports and 1 correction automatically?',
    });
    // The page around it holds the connection at a version, and its history.
    client.setQueryData(interfaceKeys.detail('c1'), {});
    client.setQueryData(interfaceKeys.history('c1'), []);
    expect(question).toHaveTextContent('No one checks them one by one, and no report is approved by this.');
    expect(post).not.toHaveBeenCalled();
    batches = [
      aBatch({
        state: 'Accepting',
        letThrough: 'Confirmed',
        letThroughUtc: '2026-12-29T15:05:00Z',
        confirmedBy: 'Clara Clerk',
        mayConfirm: false,
        reportsMade: 12,
        toDo: 29,
      }),
    ];
    await userEvent.click(within(question).getByRole('button', { name: 'Accept them' }));
    expect(post).toHaveBeenCalledExactlyOnceWith(
      '/api/v1/interfaces/batches/{batchId}/confirm',
      { batchId: batches[0]?.id },
      { reports: 40, corrections: 1 },
    );
    expect(await within(file).findByText('Being accepted automatically')).toBeInTheDocument();
    expect(file).toHaveTextContent('12 draft reports accepted so far, 29 to go.');
    expect(file).toHaveTextContent('The count, 40 draft reports and 1 correction, was confirmed by Clara Clerk');
    expect(within(file).queryByRole('button')).toBeNull();
    // What had the focus is gone.
    await waitFor(() => expect(file).toHaveFocus());
    expect(client.getQueryState(interfaceKeys.detail('c1'))?.isInvalidated).toBe(true);
    expect(client.getQueryState(interfaceKeys.history('c1'))?.isInvalidated).toBe(true);
  });

  it.each([
    ['ProcessedAgain', '45 messages processed again', '/api/v1/interfaces/messages/batches/{batchId}/confirm'],
    [
      'PutLive',
      '45 records that waited while the connection was paused',
      '/api/v1/interfaces/connections/{id}/acceptance/batches/{batchId}/confirm',
    ],
    [
      'StartedAgain',
      '45 left while acceptance was stopped',
      '/api/v1/interfaces/connections/{id}/acceptance/batches/{batchId}/confirm',
    ],
  ])('confirms %s by its own route', async (origin, title, route) => {
    batches = [aBatch({ origin })];
    list();
    await userEvent.click(within(await card(title)).getByRole('button', { name: /^Accept/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'Accept them' }));
    expect(post).toHaveBeenCalledExactlyOnceWith(route, expect.objectContaining({ batchId: batches[0]?.id }), {
      reports: 40,
      corrections: 1,
    });
  });

  it('shows the count again when it changed since, with the server’s words', async () => {
    batches = [aBatch()];
    list();
    const file = await card('A file of 45 records');
    await userEvent.click(within(file).getByRole('button', { name: /^Accept/ }));
    post.mockRejectedValue(
      new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'The count changed. Read it again.' }),
    );
    batches = [aBatch({ reports: 39 })];
    await userEvent.click(await screen.findByRole('button', { name: 'Accept them' }));
    expect(await within(file).findByText('The count changed. Read it again.')).toBeInTheDocument();
    expect(within(file).getByRole('button', { name: 'Accept 39 draft reports and 1 correction' })).toBeEnabled();
  });

  it('offers no count to confirm while the connection is paused, acceptance is stopped, or to one who may not', async () => {
    batches = [
      aBatch({ id: 'a', size: 41, connectionLive: false }),
      aBatch({ id: 'b', size: 42, acceptanceStopped: true }),
      aBatch({ id: 'c', size: 43, mayConfirm: false }),
      aBatch({ id: 'd', size: 44, mayConfirm: false, origin: 'StartedAgain' }),
    ];
    list(true);
    expect(await card('A file of 41 records')).toHaveTextContent('The connection is not turned on.');
    expect(await card('A file of 42 records')).toHaveTextContent(
      'a count cannot be confirmed until it is started again',
    );
    expect(await card('A file of 43 records')).toHaveTextContent('Someone who may import files confirms the count.');
    expect(await card('44 left while acceptance was stopped')).toHaveTextContent(
      'Someone who may turn connections on confirms the count.',
    );
    expect(screen.queryByRole('button', { name: /^Accept/ })).toBeNull();
  });

  it('tells a visitor to the demo that they confirm none', async () => {
    user = { ...user, isDemoUser: true };
    batches = [aBatch({ mayConfirm: false })];
    list();
    expect(await card('A file of 45 records')).toHaveTextContent('Visitors to the demo cannot confirm a count.');
  });

  it('folds away what is done, saying who let a large one through, and shows nothing where nothing came', async () => {
    batches = [
      aBatch({
        state: 'Done',
        size: 4812,
        reports: null,
        corrections: null,
        letThrough: 'NoPersonNeeded',
        letThroughUtc: '2026-12-29T15:05:00Z',
        reportsMade: 4700,
        correctionsMade: 12,
        forAPerson: 1,
      }),
      aBatch({ id: 'x', size: 5, state: 'NothingToAccept', reports: 0, corrections: 0, forAPerson: 0 }),
    ];
    const { container, unmount } = list();
    await userEvent.click(await screen.findByText('Earlier files and groups of messages (2)'));
    const file = await card('A file of 4,812 records');
    expect(file).toHaveTextContent('4,700 draft reports and 12 corrections accepted automatically.');
    expect(file).toHaveTextContent('1 is left to a person: Incoming review has those that still need an answer.');
    expect(file).toHaveTextContent('Nobody was asked: this connection accepts files of any size.');
    expect(await card('A file of 5 records')).toHaveTextContent('Nothing of it can be accepted automatically');
    expect((await axe(container)).violations).toEqual([]);
    unmount();
    batches = [];
    const empty = list();
    await waitFor(() => expect(read).toHaveBeenCalledTimes(2));
    expect(empty.container).toBeEmptyDOMElement();
  });

  it('does not say that nobody was asked of a file that came while acceptance was stopped, once it is started again', async () => {
    const ofAnySize = {
      letThrough: 'NoPersonNeeded',
      letThroughUtc: '2026-12-29T15:05:00Z',
      reports: null,
      corrections: null,
    } as const;
    batches = [
      aBatch({ ...ofAnySize, state: 'Done', size: 45, reportsMade: 0, correctionsMade: 0, forAPerson: 45 }),
      aBatch({ ...ofAnySize, id: 'x', state: 'Accepting', size: 46, toDo: 46, reportsMade: 0, correctionsMade: 0 }),
    ];
    list();
    expect(await card('A file of 46 records')).toHaveTextContent('Nobody was asked');
    await userEvent.click(await screen.findByText(/^Earlier files and groups/));
    const file = await card('A file of 45 records');
    expect(file).toHaveTextContent('45 are left to a person');
    expect(file).not.toHaveTextContent('Nobody was asked');
  });

  it('looks again while the engine is at work and stops after a while, when the person asks', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    batches = [aBatch({ state: 'Counting', toDo: 45, reports: 0, corrections: 0, forAPerson: 0 })];
    list();
    expect(await card('A file of 45 records')).toHaveTextContent('45 still to look at. Nothing of it is accepted yet.');
    await act(() => vi.advanceTimersByTimeAsync(5_100));
    expect(read).toHaveBeenCalledTimes(2);
    await act(() => vi.advanceTimersByTimeAsync(600_000));
    expect(read).toHaveBeenCalledTimes(90);
    const again = await screen.findByRole('button', { name: 'Check again' });
    batches = [aBatch()];
    await userEvent.setup({ advanceTimers: vi.advanceTimersByTime }).click(again);
    expect(await screen.findByRole('button', { name: /^Accept 40/ })).toBeInTheDocument();
    await act(() => vi.advanceTimersByTimeAsync(60_000));
    expect(read).toHaveBeenCalledTimes(91);
  });

  it('says nothing more of a few messages processed again, and asks of many', async () => {
    batches = [aBatch({ origin: 'ProcessedAgain', size: 3, letThrough: 'Small', state: 'Accepting' })];
    const few = mount(<FollowedBatch connectionId="c1" batchId="b" when={when} />);
    await waitFor(() => expect(read).toHaveBeenCalled());
    expect(few.container).toBeEmptyDOMElement();
    few.unmount();
    batches = [aBatch({ origin: 'ProcessedAgain' })];
    mount(<FollowedBatch connectionId="c1" batchId="b" when={when} />);
    expect(await screen.findByRole('button', { name: /^Accept 40/ })).toBeInTheDocument();
  });

  it('has words for one of each and for a word a later version stored', () => {
    expect(batchTitle({ origin: 'File', size: 1 })).toBe('A file of 1 record');
    expect(batchTitle({ origin: 'Letter', size: 2 })).toBe('2 records');
    expect([inBoth(1, 0), inBoth(0, 2), inBoth(0, 0)]).toEqual(['1 draft report', '2 corrections', 'nothing']);
  });
});

describe('how large a file may be unasked', () => {
  const part = (change: Partial<Parameters<typeof FileRulePart>[0]> = {}) => {
    const calls = { onSave: vi.fn(), onConfirm: vi.fn(), onTakeBack: vi.fn() };
    const view = render(
      <FileRulePart
        rule={theFileRule()}
        secondPersonRequired={false}
        canChange
        isBusy={false}
        when={when}
        {...calls}
        {...change}
      />,
    );
    return { ...calls, ...view };
  };

  it('saves "any size" and the number together, within its bounds', async () => {
    const { onSave, container } = part();
    const save = screen.getByRole('button', { name: 'Save the size' });
    expect(save).toBeDisabled();
    const number = screen.getByRole('textbox', { name: /Most records accepted without asking/ });
    await userEvent.clear(number);
    await userEvent.type(number, '1001');
    expect(screen.getByText('Enter a whole number from 1 to 1,000.')).toBeInTheDocument();
    expect(save).toBeDisabled();
    await userEvent.clear(number);
    await userEvent.type(number, '200');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Accept files of any size without asking' }));
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(save);
    expect(onSave).toHaveBeenCalledExactlyOnceWith(true, 200);
  });

  it('proposes what accepts more where a second person is required, and saves what accepts less', async () => {
    const { onSave, unmount } = part({ secondPersonRequired: true });
    await userEvent.click(screen.getByRole('checkbox', { name: 'Accept files of any size without asking' }));
    await userEvent.click(screen.getByRole('button', { name: 'Propose the size' }));
    expect(onSave).toHaveBeenCalledExactlyOnceWith(true, 30);
    unmount();
    // The number is also that of what is processed again, so a larger one is more even while files of any size are taken.
    part({ secondPersonRequired: true, rule: theFileRule({ anySize: true }) });
    const number = screen.getByRole('textbox', { name: /Most records accepted without asking/ });
    await userEvent.type(number, '0');
    expect(screen.getByRole('button', { name: 'Propose the size' })).toBeEnabled();
    await userEvent.clear(number);
    await userEvent.type(number, '10');
    expect(screen.getByRole('button', { name: 'Save the size' })).toBeEnabled();
  });

  it('shows what waits for a second person, whose proposer only takes it back', async () => {
    const proposal = {
      anySize: true,
      largestUnasked: 30,
      proposedBy: 'Ada Admin',
      proposedByMe: false,
      proposedAtUtc: '2026-12-29T15:00:00Z',
      lapsesUtc: '2027-01-05T15:00:00Z',
    };
    const { onConfirm, unmount } = part({ rule: theFileRule({ revision: 1, proposal }) });
    expect(
      screen.getByText(/^Waiting for a second person: files of any size, and anything else of up to 30 records/),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Confirm the size' }));
    expect(onConfirm).toHaveBeenCalledOnce();
    unmount();
    const mine = part({ rule: theFileRule({ revision: 1, proposal: { ...proposal, proposedByMe: true } }) });
    expect(screen.queryByRole('button', { name: 'Confirm the size' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Take back the size' }));
    expect(mine.onTakeBack).toHaveBeenCalledOnce();
  });

  it('reads as words to one who may not change it', () => {
    part({ canChange: false, rule: theFileRule({ anySize: true }) });
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.getByText('files of any size, and anything else of up to 30 records')).toBeInTheDocument();
  });
});

describe('the second person', () => {
  const activator = ['interface.read', 'interface.activate'];
  const proposal = {
    proposedBy: 'Ada Admin',
    byMe: false,
    proposedAtUtc: '2026-12-29T15:00:00.1234567Z',
    lapsesUtc: '2027-01-05T15:00:00Z',
  };

  it('is proposed to end by who may change the setting, and stays until someone else confirms', async () => {
    user = { ...user, permissions: [...activator, 'admin.config'] };
    const { container } = mount(<SecondPersonNote when={when} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Propose to stop requiring one' }));
    const question = await screen.findByRole('alertdialog', { name: 'Propose to stop requiring a second person?' });
    post.mockResolvedValue({ required: true, endProposal: { ...proposal, byMe: true } });
    await userEvent.click(within(question).getByRole('button', { name: 'Propose it' }));
    expect(post).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/second-person/end', undefined, undefined);
    expect(await screen.findByText('You proposed it, so someone else confirms it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Confirm' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
    remove.mockResolvedValue({ required: true, endProposal: null });
    await userEvent.click(screen.getByRole('button', { name: 'Take back' }));
    expect(remove).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/second-person/end');
    expect(await screen.findByRole('button', { name: 'Propose to stop requiring one' })).toBeInTheDocument();
  });

  it('is ended by the second person, who confirms the proposal they read', async () => {
    user = { ...user, permissions: activator };
    secondPerson = { required: true, endProposal: proposal };
    mount(<SecondPersonNote when={when} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Confirm' }));
    post.mockResolvedValue({ required: false, endProposal: null });
    await userEvent.click(await screen.findByRole('button', { name: 'Stop requiring it' }));
    expect(post).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/second-person/end/confirm', undefined, {
      proposedAtUtc: proposal.proposedAtUtc,
    });
    expect(
      await screen.findByText('Your agency no longer requires a second person for its interfaces.'),
    ).toBeInTheDocument();
  });

  it('is only told to one who may not end it, and takes no room where none is required', async () => {
    user = { ...user, permissions: activator };
    const { unmount } = mount(<SecondPersonNote when={when} />);
    expect(await screen.findByText(/^Your agency requires a second person before a connection/)).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
    unmount();
    secondPerson = { required: false, endProposal: null };
    read.mockClear();
    const { container } = mount(<SecondPersonNote when={when} />);
    await waitFor(() => expect(read).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });
});
