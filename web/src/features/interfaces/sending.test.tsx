// How a connection sends, on its page, with the API replaced: the address and the secret in words, the secret typed once and kept
// nowhere, what a check found in plain words, and what each person may do.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Connection } from './api';
import type { Sending } from './sending';
import { setUpSteps } from './steps';
import { aConnection, aSending, countyJail, jailHttps, traffic } from './testConnection';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
}));
let permissions: string[] = [];
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

let sending: Sending;
const storeSecret = vi.fn();
const checkConnection = vi.fn();
vi.mock('./sending', async (original) => {
  const real = await original<typeof import('./sending')>();
  return {
    ...real,
    sendingQuery: (id: string) => ({
      queryKey: real.sendingQuery(id).queryKey,
      queryFn: () => Promise.resolve(sending),
    }),
    storeSecret: (...args: unknown[]) => storeSecret(...args) as unknown,
    checkConnection: (...args: unknown[]) => checkConnection(...args) as unknown,
  };
});

const { SendingSection } = await import('./SendingSection');
const { sendingStep } = await import('./sending');
const { ApiProblem } = await import('../../api/problems');

const secret = 'kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA';
const dateOf = (utc: string) => utc.slice(0, 10);
const jail = (change: Partial<Connection> = {}) =>
  aConnection({ name: 'County jail', connectorKey: 'county-jail', connector: countyJail, status: 'Test', ...change });
let client: QueryClient;

async function open(connection: Connection, held: Partial<Sending> = {}) {
  sending = aSending(held);
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <SendingSection connection={connection} dateOf={dateOf} />
    </QueryClientProvider>,
  );
  await screen.findByText('Signing secret');
  return view;
}

const nothingStored = {
  hasSecret: false,
  secretStoredUtc: null,
  secretStoredBy: null,
  secretEndsUtc: null,
  needs: ['its signing secret must be stored'],
  checkRefusal: 'Nothing can be sent yet: its signing secret must be stored.',
};

beforeEach(() => {
  permissions = ['interface.read', 'interface.configure', 'interface.keys'];
  vi.clearAllMocks();
});

it('says where records go and how the secret stands, and is accessible', async () => {
  const { container } = await open(jail());
  expect(screen.getByText(/it is a simulator, and nothing leaves it/)).toBeInTheDocument();
  expect(screen.getByText('Stored Dec 1, 2026 by Ada Admin, good until Dec 1, 2120')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Check the connection' })).toBeEnabled();
  expect((await axe(container)).violations).toEqual([]);
});

it('shows the approved address, and says who enters one where there is none', async () => {
  const connection = jail({ connector: jailHttps });
  const { unmount } = await open(connection, { callsOut: true, address: 'https://jail.example.test/arrests' });
  expect(screen.getByText('https://jail.example.test/arrests')).toBeInTheDocument();
  unmount();
  await open(connection, { callsOut: true });
  expect(screen.getByText(/Only whoever runs this server can enter it/)).toBeInTheDocument();
});

it('stores the secret as it was typed, and keeps it nowhere', async () => {
  storeSecret.mockImplementation(() => Promise.resolve((sending = aSending())));
  await open(jail(), nothingStored);
  expect(screen.getByText('None stored yet')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Check the connection' })).toBeDisabled();
  expect(screen.getByText(/It cannot be checked now\. Nothing can be sent yet/)).toBeInTheDocument();
  const user = userEvent.setup();
  await user.click(screen.getByRole('button', { name: 'Store the secret' }));
  const dialog = await screen.findByRole('dialog', { name: 'Store the signing secret' });
  const box = within(dialog).getByLabelText(/Signing secret/);
  expect(box).toHaveAttribute('type', 'password');
  expect(within(dialog).getByRole('button', { name: 'Store the secret' })).toBeDisabled();
  await user.type(box, secret);
  await user.click(within(dialog).getByRole('button', { name: 'Store the secret' }));

  expect(await screen.findByText('The signing secret is stored.')).toBeInTheDocument();
  expect(storeSecret).toHaveBeenCalledExactlyOnceWith(jail().id, secret);
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  expect(await screen.findByText(/^Stored Dec 1, 2026/)).toBeInTheDocument();
  const cached = client.getQueryCache().getAll();
  expect(JSON.stringify(cached.map((q) => q.state.data))).not.toContain(secret);
  expect(JSON.stringify(client.getMutationCache().getAll())).not.toContain(secret);
  expect(document.body.innerHTML).not.toContain(secret);
});

it('says that a new secret takes the old one’s place at once, and keeps what was typed when it is refused', async () => {
  const detail = 'The secret repeats a few characters. Ask the other party for a random one.';
  storeSecret.mockRejectedValue(new ApiProblem(422, { status: 422, code: 'interface.secret.weak', detail }));
  await open(jail());
  const user = userEvent.setup();
  await user.click(screen.getByRole('button', { name: 'Replace the secret' }));
  const dialog = await screen.findByRole('dialog', { name: 'Replace the signing secret' });
  expect(dialog).toHaveTextContent('takes the place of the old one at once');
  await user.type(within(dialog).getByLabelText(/Signing secret/), 'ab');
  await user.click(within(dialog).getByRole('button', { name: 'Replace the secret' }));
  expect(await within(dialog).findByText(detail)).toBeInTheDocument();
  expect(within(dialog).getByLabelText(/Signing secret/)).toHaveValue('ab');
});

it('says what a check found, and takes the focus to it', async () => {
  checkConnection.mockResolvedValueOnce({
    answered: false,
    cause: 'CredentialRefused',
    reason: 'The other system refused our signature (it answered 401).',
  });
  await open(jail());
  const user = userEvent.setup();
  await user.click(screen.getByRole('button', { name: 'Check the connection' }));
  const refused = await screen.findByText('The other system refused our signature (it answered 401).');
  await waitFor(() => expect(document.activeElement).toContainElement(refused));

  checkConnection.mockResolvedValueOnce({ answered: true, cause: null, reason: null });
  await user.click(screen.getByRole('button', { name: 'Check the connection' }));
  expect(await screen.findByText('It answered, and takes our signature')).toBeInTheDocument();
  expect(screen.getByText('The check told County jail of no record.')).toBeInTheDocument();
  expect(screen.queryByText(/refused our signature/)).toBeNull();
});

it('warns only a connection that is on that nothing can be sent', async () => {
  const { unmount } = await open(jail(), nothingStored);
  expect(screen.queryByText(/Nothing can be sent now/)).toBeNull();
  unmount();
  await open(jail({ status: 'Live' }), nothingStored);
  expect(screen.getByText('Nothing can be sent now: its signing secret must be stored')).toBeInTheDocument();
});

it('offers each person what they may do, and no secret where the server allows no real traffic', async () => {
  permissions = ['interface.read'];
  const reader = await open(jail());
  expect(screen.queryByRole('button')).toBeNull();
  reader.unmount();
  permissions = ['interface.read', 'interface.configure'];
  const setter = await open(jail());
  expect(screen.queryByRole('button', { name: /secret/ })).toBeNull();
  setter.unmount();
  permissions = ['interface.read', 'interface.configure', 'interface.keys'];
  await open(jail({ connector: { ...jailHttps, canGoLive: false } }), { ...nothingStored, callsOut: true });
  expect(screen.queryByRole('button', { name: /secret/ })).toBeNull();
});

describe('the set-up step', () => {
  const stepOf = (connection: Connection, held: Sending | undefined) =>
    setUpSteps(connection, undefined, traffic(), undefined, held, undefined, dateOf).find((s) => s.key === 'sending');

  it('is only a connection’s that signs, unknown until it is read, and done once nothing is needed', () => {
    expect(stepOf(aConnection(), undefined)).toBeUndefined();
    expect(stepOf(jail(), undefined)).toMatchObject({ isDone: false, isUnknown: true });
    expect(stepOf(jail(), aSending())).toMatchObject({
      isDone: true,
      details: ['Signing secret: stored Dec 1, 2026 by Ada Admin, good until Dec 1, 2120'],
    });
  });

  it('says what is needed, and where, or that the server takes none', () => {
    const held = aSending(nothingStored);
    expect(sendingStep(jail(), held, dateOf)).toEqual({
      isDone: false,
      details: ['Still needed: its signing secret must be stored', 'See “How records are sent” below'],
    });
    const off = jail({ connector: { ...jailHttps, canGoLive: false } });
    expect(sendingStep(off, held, dateOf).details[1]).toMatch(/allows no real traffic/);
  });
});
