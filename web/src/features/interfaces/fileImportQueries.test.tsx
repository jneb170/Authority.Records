// Importing a file with the router and the API replaced: which files are refused before they are sent, that the file goes to
// the connection chosen as it is, what each outcome is called, and that following it stops.
import { useEffect, useState, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { FileBatch, FileConnection } from './fileImportQueries';

let setBatch: (id: string | undefined) => void = () => undefined;
const navigate = vi.fn(({ search }: { search: { batch?: string } }) => {
  setBatch(search.batch);
  return Promise.resolve();
});
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  useNavigate: () => navigate,
}));
const reviewer = { userId: 'me', isDemoUser: false, permissions: ['interface.review', 'call.read', 'interface.read'] };
let user = reviewer;
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => user,
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } }),
}));

let connections: FileConnection[] = [];
let batches: FileBatch[] = [];
const sent = vi.fn();
const answer = (data: unknown) => Promise.resolve({ data });
/** Holds the upload's answer back, for what happens meanwhile. */
let uploadWaits = Promise.resolve();
let readFails = false;
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string) =>
      readFails
        ? Promise.reject(new TypeError('Failed to fetch'))
        : answer(path.endsWith('file-connections') ? connections : batches.length > 1 ? batches.shift() : batches[0]),
    POST: (path: string, init: { params: { path: { id: string } }; body: File; headers: object }) => {
      sent(path, init.params.path.id, init.body.name, init.headers);
      return uploadWaits.then(() => answer({ batchId: 'b1', items: 3 }));
    },
  },
}));

const { ImportCallsScreen } = await import('./ImportCallsScreen');
const { batchPolls, dayFileProblem, fileBatchQuery, fileConnectionsQuery, outcomeLines } =
  await import('./fileImportQueries');

function Host({ start }: { start: string | undefined }) {
  const [batch, set] = useState(start);
  useEffect(() => {
    setBatch = set;
  }, []);
  return <ImportCallsScreen batchId={batch} />;
}
const newClient = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });
const mount = (start?: string, client = newClient()) => {
  return render(
    <QueryClientProvider client={client}>
      <Host start={start} />
    </QueryClientProvider>,
  );
};

const cad: FileConnection = { id: 'c1', name: 'Day file', connectorName: 'File', maxBytes: 8_388_608, maxItems: 5000 };
const aBatch = (change: Partial<FileBatch> = {}): FileBatch => ({
  batchId: 'b1',
  connectionId: 'c1',
  connectionName: 'Day file',
  testMode: false,
  receivedUtc: '2026-12-20T20:00:00Z',
  uploadedBy: 'Sam Ruiz',
  messages: 3,
  finished: true,
  counts: [
    { outcome: 'Stored', heldCause: null, messages: 1 },
    { outcome: 'Held', heldCause: 'UnmatchedCode', messages: 2 },
  ],
  ...change,
});
const aFile = (name = 'calls.csv', type = 'text/csv') => new File(['CFS Number\n1'], name, { type });
const choose = (file: File) =>
  userEvent.upload(document.querySelector('input[type=file]') as HTMLInputElement, file, { applyAccept: false });

beforeEach(() => {
  user = reviewer;
  connections = [cad];
  batches = [aBatch()];
  uploadWaits = Promise.resolve();
  readFails = false;
  vi.clearAllMocks();
});

it('imports a file to the only connection there is, and says what became of it', async () => {
  const { container } = mount();
  expect(await screen.findByText('Day file')).toBeInTheDocument();
  await choose(aFile());
  await userEvent.click(screen.getByRole('button', { name: 'Import the file' }));
  expect(await screen.findByText('Every call in the file has been worked through.')).toBeInTheDocument();
  expect(sent).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/connections/{id}/files', 'c1', 'calls.csv', {
    'Content-Type': 'text/csv',
  });
  const [held, stored] = screen.getAllByRole('listitem');
  expect(held).toHaveTextContent('2 held: a code nobody has matched.');
  expect(held).toHaveTextContent(
    'Match the codes, then have them processed again under Interfaces, or upload the same file again.',
  );
  expect(stored).toHaveTextContent('1 added to the calls');
  expect(screen.getByRole('link', { name: 'Match codes' })).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'See what needs attention' })).toHaveAttribute(
    'href',
    '/app/admin/interfaces/messages',
  );
  expect((await axe(container)).violations).toEqual([]);
});

it('asks which connection when there are several', async () => {
  connections = [cad, { ...cad, id: 'c2', name: 'Night file' }];
  mount();
  await screen.findByRole('button', { name: /Connection/ });
  await choose(aFile());
  expect(screen.getByRole('button', { name: 'Import the file' })).toBeDisabled();
  await userEvent.click(screen.getByRole('button', { name: /Connection/ }));
  await userEvent.click(await screen.findByRole('option', { name: 'Night file' }));
  await userEvent.click(screen.getByRole('button', { name: 'Import the file' }));
  expect(sent.mock.lastCall?.[1]).toBe('c2');
});

it('follows an upload until its last call is worked through', async () => {
  const working = { finished: false, counts: [{ outcome: 'Waiting' as const, heldCause: null, messages: 3 }] };
  batches = [aBatch(working), aBatch()];
  mount('b1');
  expect(await screen.findByText(/Working through the calls/)).toBeInTheDocument();
  // The next read comes by itself; the wait is only a guard against one that never does.
  const done = await screen.findByText('Every call in the file has been worked through.', {}, { timeout: 15_000 });
  expect(done).toBeInTheDocument();
}, 20_000);

it('stops following when the work is done, or has gone on too long', () => {
  const { refetchInterval } = fileBatchQuery('live', 'b1');
  const after = (dataUpdateCount: number, data?: FileBatch, status = 'success') =>
    (refetchInterval as (q: unknown) => number | false)({ state: { data, dataUpdateCount, status } });
  expect(after(1, aBatch({ finished: false }))).toBeGreaterThan(0);
  expect(after(1, aBatch())).toBe(false);
  expect(after(1000, aBatch({ finished: false }))).toBe(false);
  expect(after(0)).toBe(false);
  expect(after(1, aBatch({ finished: false }), 'error')).toBe(false);
});

it('offers to check again once it stopped following an upload whose counts never move', async () => {
  const paused = aBatch({ finished: false, counts: [{ outcome: 'Waiting', heldCause: null, messages: 3 }] });
  batches = [paused];
  const client = newClient();
  for (let read = 1; read < batchPolls; read++) client.setQueryData(fileBatchQuery('live', 'b1').queryKey, paused);
  mount('b1', client);
  expect(await screen.findByRole('button', { name: 'Check again' })).toBeInTheDocument();
});

it('stops at a read that failed, keeps the last counts, and goes on when asked', async () => {
  batches = [aBatch({ finished: false, counts: [{ outcome: 'Waiting', heldCause: null, messages: 3 }] })];
  const client = newClient();
  mount('b1', client);
  expect(await screen.findByText('0 of 3 worked through')).toBeInTheDocument();
  readFails = true;
  await act(() => client.refetchQueries({ queryKey: fileBatchQuery('live', 'b1').queryKey }));
  expect(await screen.findByText('Could not look again: these counts are the last ones read')).toBeInTheDocument();
  expect(screen.getByText('0 of 3 worked through')).toBeInTheDocument();
  readFails = false;
  batches = [aBatch()];
  await userEvent.click(screen.getByRole('button', { name: 'Check again' }));
  expect(await screen.findByText('Every call in the file has been worked through.')).toBeInTheDocument();
  // The button is gone.
  await waitFor(() => expect(screen.getByRole('region', { name: 'What became of the file' })).toHaveFocus());
});

it('can look again after a first read that failed, and keeps the focus', async () => {
  readFails = true;
  mount('b1');
  const user = userEvent.setup();
  await user.click(await screen.findByRole('button', { name: 'Check again' }));
  // On the button, or on the message it came back in.
  await waitFor(() => expect(screen.getByRole('button', { name: 'Check again' })).toBeEnabled());
  await waitFor(() => expect(document.activeElement).toHaveTextContent(/Check again$/));
  expect(document.activeElement).not.toBe(document.body);
  readFails = false;
  await user.click(screen.getByRole('button', { name: 'Check again' }));
  await waitFor(() => expect(screen.getByRole('region', { name: 'What became of the file' })).toHaveFocus());
});

it('shows the result to who stayed, also when the connection was paused while the file was sent', async () => {
  let arrive: () => void = () => undefined;
  uploadWaits = new Promise((resolve) => (arrive = resolve));
  const client = newClient();
  mount(undefined, client);
  await screen.findByText('Day file');
  await choose(aFile());
  await userEvent.click(screen.getByRole('button', { name: 'Import the file' }));
  connections = [];
  await act(() => client.refetchQueries({ queryKey: fileConnectionsQuery.queryKey }));
  expect(await screen.findByText('No connection takes a file yet')).toBeInTheDocument();
  arrive();
  expect(await screen.findByText('Every call in the file has been worked through.')).toBeInTheDocument();
});

it('does not bring back who left while the file was sent', async () => {
  let arrive: () => void = () => undefined;
  uploadWaits = new Promise((resolve) => (arrive = resolve));
  const { unmount } = mount();
  await screen.findByText('Day file');
  await choose(aFile());
  await userEvent.click(screen.getByRole('button', { name: 'Import the file' }));
  expect(sent).toHaveBeenCalled();
  unmount();
  arrive();
  await new Promise((resolve) => setTimeout(resolve));
  expect(navigate).not.toHaveBeenCalled();
});

it('takes no file from a demo visitor, and says why', async () => {
  user = { ...reviewer, isDemoUser: true };
  mount();
  expect(await screen.findByText('Visitors to the demo cannot import a file')).toBeInTheDocument();
  expect(document.querySelector('input[type=file]')).toBeNull();
});

it('says so when no connection takes a file', async () => {
  connections = [];
  mount();
  expect(await screen.findByText('No connection takes a file yet')).toBeInTheDocument();
});

it('refuses a file it could not send', () => {
  const sized = (size: number) => Object.defineProperty(aFile(), 'size', { value: size });
  expect(dayFileProblem(aFile('calls.xlsx', ''), 100)).toMatch(/CSV, JSON or XML/);
  expect(dayFileProblem(sized(0), 100)).toMatch(/empty/);
  expect(dayFileProblem(sized(101), 100)).toMatch(/at most/);
  expect(dayFileProblem(sized(100), 100)).toBeUndefined();
});

it('has words for every outcome, and leaves out one that counts nothing', () => {
  const all = [
    'Waiting',
    'Duplicate',
    'Stored',
    'Suggested',
    'Superseded',
    'Held',
    'Failed',
    'Skipped',
    'Tested',
  ] as const;
  const lines = outcomeLines(all.map((outcome) => ({ outcome, heldCause: null, messages: 1 })));
  expect(lines).toHaveLength(all.length);
  expect(lines.slice(0, 2).every((l) => l.needsPerson)).toBe(true);
  expect(lines.slice(2).some((l) => l.needsPerson)).toBe(false);
  expect(outcomeLines([{ outcome: 'Stored', heldCause: null, messages: 0 }])).toEqual([]);
});
