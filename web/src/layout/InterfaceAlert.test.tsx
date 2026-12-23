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
  Link: ({ children, to, search }: { children: ReactNode; to: string; search: { connection?: string } }) => (
    <a href={`/app${to}${search.connection ? `?connection=${search.connection}` : ''}`}>{children}</a>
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
  ...change,
});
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
