import { type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { interfaceAlertQuery, type InterfaceProblem } from '../api/interfaceAlert';
import type { CurrentUser } from '../auth/session';

let pathname = '/';
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useRouterState: () => pathname,
  Link: ({
    children,
    to,
    search,
    params,
  }: {
    children: ReactNode;
    to: string;
    search?: { connection?: string };
    params?: { connectionId: string };
  }) => (
    <a
      href={`/app${to.replace('$connectionId', params?.connectionId ?? '')}${search?.connection ? `?connection=${search.connection}` : ''}`}
    >
      {children}
    </a>
  ),
}));
const read = vi.fn();
vi.mock('../api/client', async (original) => ({
  ...(await original<typeof import('../api/client')>()),
  unwrap: () => Promise.resolve({ problems: read() as unknown }),
}));

const problem = (change: Partial<InterfaceProblem> = {}): InterfaceProblem => ({
  connectionId: 'c1',
  connectionName: 'County dispatch',
  held: 12,
  failed: 0,
  notProcessed: 0,
  sinceUtc: '2026-12-21T15:00:00',
  latestUtc: '2026-12-21T16:00:00',
  sendProblem: null,
  notSent: 0,
  sendLate: 0,
  sendNeeds: [],
  acceptanceStopped: false,
  acceptanceStopReason: null,
  ...change,
});
/** A connection with nothing wrong but that its automatic acceptance stopped. */
const stopped = (change: Partial<InterfaceProblem> = {}) =>
  problem({ held: 0, acceptanceStopped: true, acceptanceStopReason: 'TooMany', ...change });
const holding = (...permissions: string[]) => ({ permissions }) as unknown as CurrentUser;
const replayer = holding('interface.read', 'interface.replay');

// The dismissals last as long as the page is loaded, so each test loads it afresh.
async function mount(user = replayer) {
  vi.resetModules();
  const { InterfaceAlertBanner, InterfaceAlertCount } = await import('./InterfaceAlert');
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = () => (
    <QueryClientProvider client={client}>
      <a href="/app/admin/interfaces">
        <InterfaceAlertCount />
      </a>
      <InterfaceAlertBanner user={user} />
      <main id="main-content" tabIndex={-1} />
    </QueryClientProvider>
  );
  const view = render(ui());
  await act(() => Promise.resolve());
  return { client, again: () => view.rerender(ui()) };
}

beforeEach(() => {
  pathname = '/';
  vi.clearAllMocks();
});

it('counts connections, not messages, and says what is wrong with the only one', async () => {
  read.mockReturnValue([problem({ failed: 1 })]);
  await mount();
  expect(await screen.findByRole('link', { name: '1 connection needs attention' })).toBeInTheDocument();
  const banner = screen.getByTestId('interface-alert');
  expect(banner).toHaveTextContent('County dispatch needs attention. 12 messages are held and 1 failed.');
  expect(screen.getByRole('link', { name: 'See the messages' })).toHaveAttribute(
    'href',
    '/app/admin/interfaces/messages?connection=c1',
  );
});

it('names several connections in one line', async () => {
  read.mockReturnValue([problem(), problem({ connectionId: 'c2', connectionName: 'Jail', held: 0, notProcessed: 1 })]);
  await mount();
  expect(await screen.findByTestId('interface-alert')).toHaveTextContent(
    '2 interface connections need attention: County dispatch, Jail.',
  );
  expect(screen.getByRole('link', { name: '2 connections need attention' })).toBeInTheDocument();
});

it('stays dismissed until there is a newer problem', async () => {
  read.mockReturnValue([problem()]);
  const { client } = await mount();
  await userEvent.click(await screen.findByRole('button', { name: 'Dismiss the interface alert' }));
  expect(screen.queryByTestId('interface-alert')).toBeNull();
  await waitFor(() => expect(screen.getByRole('main')).toHaveFocus());
  // The count stays: the problem does.
  expect(screen.getByRole('link', { name: '1 connection needs attention' })).toBeInTheDocument();
  // The same problem with more of its messages through is no news; another message is.
  await act(async () => {
    client.setQueryData(interfaceAlertQuery.queryKey, { problems: [problem({ held: 3 })] });
    await Promise.resolve();
  });
  expect(screen.queryByTestId('interface-alert')).toBeNull();
  await act(async () => {
    client.setQueryData(interfaceAlertQuery.queryKey, { problems: [problem({ latestUtc: '2026-12-21T17:00:00' })] });
    await Promise.resolve();
  });
  expect(await screen.findByTestId('interface-alert')).toBeInTheDocument();
});

it('is not on the page it leads to, nor for who can do nothing about it, nor when nothing is wrong', async () => {
  read.mockReturnValue([problem()]);
  pathname = '/admin/interfaces/messages';
  const { again } = await mount();
  await screen.findByRole('link', { name: '1 connection needs attention' });
  expect(screen.queryByTestId('interface-alert')).toBeNull();
  pathname = '/admin/interfaces';
  again();
  expect(screen.getByTestId('interface-alert')).toBeInTheDocument();
});

it('shows a reader the count alone', async () => {
  read.mockReturnValue([problem()]);
  await mount(holding('interface.read'));
  expect(await screen.findByRole('link', { name: '1 connection needs attention' })).toBeInTheDocument();
  expect(screen.queryByTestId('interface-alert')).toBeNull();
});

describe('a connection whose automatic acceptance stopped (roadmap 1G.0 PR 23)', () => {
  const activator = holding('interface.read', 'interface.activate');

  it('tells who may start it again why, and leads to the connection', async () => {
    read.mockReturnValue([stopped()]);
    await mount(activator);
    expect(await screen.findByRole('link', { name: '1 connection needs attention' })).toBeInTheDocument();
    expect(screen.getByTestId('interface-alert')).toHaveTextContent(
      'County dispatch needs attention. Automatic acceptance stopped: more arrived within an hour than it may accept. What it brings waits for a person in Incoming review.',
    );
    expect(screen.getByRole('link', { name: 'Open the connection' })).toHaveAttribute(
      'href',
      '/app/admin/interfaces/connections/c1',
    );
  });

  it('is counted for a reader who can only have messages processed again, with no banner of it', async () => {
    read.mockReturnValue([stopped()]);
    await mount(replayer);
    expect(await screen.findByRole('link', { name: '1 connection needs attention' })).toBeInTheDocument();
    expect(screen.queryByTestId('interface-alert')).toBeNull();
  });

  it('says both where messages are held too, each to who can act on it, and then leads to the messages', async () => {
    read.mockReturnValue([stopped({ held: 2 })]);
    await mount(holding('interface.read', 'interface.activate', 'interface.replay'));
    expect(await screen.findByTestId('interface-alert')).toHaveTextContent(
      'Automatic acceptance stopped: more arrived within an hour than it may accept. What it brings waits for a person in Incoming review. 2 messages are held.',
    );
    expect(screen.getByRole('link', { name: 'See the messages' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Open the connection' })).toBeNull();
  });

  it('shows the one who can only start it again the stop alone', async () => {
    read.mockReturnValue([stopped({ held: 2 })]);
    await mount(activator);
    const banner = await screen.findByTestId('interface-alert');
    expect(banner).toHaveTextContent('Automatic acceptance stopped');
    expect(banner).not.toHaveTextContent('held');
    expect(screen.getByRole('link', { name: 'Open the connection' })).toBeInTheDocument();
  });

  it('stays on the messages page, which says nothing of a stop, and leaves out what that page says itself', async () => {
    const both = holding('interface.read', 'interface.activate', 'interface.replay');
    read.mockReturnValue([stopped({ held: 2 })]);
    pathname = '/admin/interfaces/messages';
    const { again } = await mount(both);
    const banner = await screen.findByTestId('interface-alert');
    expect(banner).toHaveTextContent('Automatic acceptance stopped');
    expect(banner).not.toHaveTextContent('held');
    expect(screen.getByRole('link', { name: 'Open the connection' })).toBeInTheDocument();
    // And the other way round on the connection's page.
    pathname = '/admin/interfaces/connections/c1';
    again();
    expect(screen.getByTestId('interface-alert')).toHaveTextContent('County dispatch needs attention. 2 messages are held.');
    expect(screen.getByRole('link', { name: 'See the messages' })).toBeInTheDocument();
  });

  it('leads to each stopped connection where there are several, and to the messages only for what is there', async () => {
    const both = holding('interface.read', 'interface.activate', 'interface.replay');
    read.mockReturnValue([stopped(), stopped({ connectionId: 'c2', connectionName: 'Jail' })]);
    const { client } = await mount(both);
    expect(await screen.findByTestId('interface-alert')).toHaveTextContent(
      '2 interface connections need attention: County dispatch, Jail.',
    );
    expect(screen.getByRole('link', { name: 'Jail' })).toHaveAttribute('href', '/app/admin/interfaces/connections/c2');
    expect(screen.queryByRole('link', { name: 'See the messages' })).toBeNull();
    await act(async () => {
      client.setQueryData(interfaceAlertQuery.queryKey, {
        problems: [stopped(), problem({ connectionId: 'c2', connectionName: 'Jail' })],
      });
      await Promise.resolve();
    });
    expect(await screen.findByRole('link', { name: 'See the messages' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'County dispatch' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Jail' })).toBeNull();
  });

  it('is not on the connection it leads to, and says less for a reason it does not know', async () => {
    read.mockReturnValue([stopped()]);
    pathname = '/admin/interfaces/connections/c1';
    await mount(activator);
    await screen.findByRole('link', { name: '1 connection needs attention' });
    expect(screen.queryByTestId('interface-alert')).toBeNull();

    const { stopText } = await import('./InterfaceAlert');
    expect(stopText({ acceptanceStopReason: 'SomethingNewer' })).toBe(
      'Automatic acceptance stopped. What it brings waits for a person in Incoming review.',
    );
    expect(stopText({ acceptanceStopReason: 'AgreementDue' })).toContain('the review date of its agreement has passed');
  });
});

it('shows nothing when no connection has a problem', async () => {
  read.mockReturnValue([]);
  await mount();
  expect(screen.getByRole('link')).toBeEmptyDOMElement();
  expect(screen.queryByTestId('interface-alert')).toBeNull();
});

it('says what is wrong with sending, alone or beside what came in', async () => {
  const { problemText } = await import('./InterfaceAlert');
  const quiet = { held: 0, failed: 0, notProcessed: 0 };
  expect(problemText(problem({ ...quiet, sendProblem: 'TimedOut' }))).toBe(
    'It is not answering, so nothing can be sent to it now.',
  );
  expect(problemText(problem({ ...quiet, sendProblem: 'CredentialRefused', notSent: 1 }))).toBe(
    'It refuses our credential, so nothing can be sent to it now. 1 record could not be sent.',
  );
  expect(problemText(problem({ held: 1, sendLate: 2 }))).toBe(
    '1 message is held. 2 records should have been sent by now.',
  );
  expect(
    problemText(problem({ ...quiet, sendProblem: 'NoAnswer', sendNeeds: ['its signing secret has expired'] })),
  ).toBe('Nothing can be sent now: its signing secret has expired.');
});
