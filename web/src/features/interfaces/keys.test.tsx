// The key page with the router and the API replaced: what it shows of each key and to whom, that a new key is shown once and
// then forgotten, that a refusal keeps what was typed, and that stopping one asks first.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { interfaceKeys, type Connection } from './api';
import { keyStep, onReplacing, typedNetworks, type ConnectionKey, type ConnectionKeys } from './connectionKeys';
import { aCadConnection, aConnection, aKey, cadFile, cadHttps, countyJail, signed } from './testConnection';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle' }),
}));
let permissions: string[] = [];
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', hotkeys: [] } }),
}));

let connection: Connection;
let keys: ConnectionKeys;
vi.mock('./api', async (original) => {
  const real = await original<typeof import('./api')>();
  return {
    ...real,
    connectionQuery: (id: string) => ({
      queryKey: real.interfaceKeys.detail(id),
      queryFn: () => Promise.resolve(connection),
    }),
  };
});
const makeKey = vi.fn();
const replaceKey = vi.fn();
const revokeKey = vi.fn();
vi.mock('./connectionKeys', async (original) => {
  const real = await original<typeof import('./connectionKeys')>();
  return {
    ...real,
    connectionKeysQuery: (id: string) => ({
      queryKey: real.connectionKeysQuery(id).queryKey,
      queryFn: () => Promise.resolve(keys),
    }),
    makeKey: (...args: unknown[]) => makeKey(...args) as unknown,
    replaceKey: (...args: unknown[]) => replaceKey(...args) as unknown,
    revokeKey: (...args: unknown[]) => revokeKey(...args) as unknown,
  };
});

const { KeysScreen } = await import('./KeysScreen');
const { ApiProblem } = await import('../../api/problems');

const secret = `ar_test_0123456789abcdef_${'0'.repeat(60)}9f3a`;
let client: QueryClient;

async function open(change: Connection, held: Partial<ConnectionKeys> = {}) {
  connection = change;
  keys = { takesKeys: true, canMake: [], keys: [], ...held };
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <KeysScreen connectionId={change.id} />
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', { level: 1, name: 'Keys' });
  return view;
}

const cad = (change: Partial<Connection> = {}) =>
  aCadConnection({ connectorKey: 'cad-https', connector: cadHttps, agreement: signed, status: 'Test', ...change });

beforeEach(() => {
  permissions = ['interface.read', 'interface.keys'];
  vi.clearAllMocks();
});

describe('Keys', () => {
  it('shows what each key is good for and what to tell the other side, and is accessible', async () => {
    const { container } = await open(cad(), {
      keys: [
        aKey({ networks: ['203.0.113.0/24'] }),
        aKey({
          id: 'k0',
          lastFour: '1111',
          state: 'Revoked',
          stateLabel: 'Revoked',
          works: false,
          canReplace: false,
          canRevoke: false,
          stopsUtc: '2026-12-01T14:00:00',
        }),
      ],
    });
    expect(screen.getByText(/ar_test_0123456789abcdef, ending 9f3a/)).toBeInTheDocument();
    expect(screen.getByText('203.0.113.0/24')).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: /^Revoke/ })).toHaveLength(1);
    expect(
      screen.getByText(`POST ${window.location.origin}/api/v1/systems/messages/call-for-service`),
    ).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('makes a key for the networks typed, shows it once, and forgets it', async () => {
    makeKey.mockResolvedValue({ secret, key: aKey() });
    await open(cad(), { canMake: ['Test', 'Live'] });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Make a test key' }));
    await user.type(screen.getByRole('textbox', { name: /Networks/ }), '203.0.113.0/24{enter}198.51.100.7');
    await user.click(screen.getByRole('button', { name: 'Make the key' }));

    const made = await screen.findByRole('region', { name: 'The new test key' });
    expect(makeKey).toHaveBeenCalledExactlyOnceWith(connection.id, 'Test', ['203.0.113.0/24', '198.51.100.7']);
    expect(within(made).getByText(secret)).toBeInTheDocument();
    expect(within(made).getByText(/Collin County dispatch/)).toBeInTheDocument();
    await user.click(within(made).getByRole('button', { name: 'Copy' }));
    expect(await navigator.clipboard.readText()).toBe(secret);
    // Nowhere but on the page: not in the query cache, which outlives it.
    expect(
      JSON.stringify(
        client
          .getQueryCache()
          .getAll()
          .map((q) => q.state.data),
      ),
    ).not.toContain(secret);
    expect(JSON.stringify(client.getMutationCache().getAll())).not.toContain(secret);

    // A second one would take its place on the page, and it is shown nowhere else.
    expect(screen.getByRole('button', { name: 'Make a live key' })).toBeDisabled();
    await user.click(within(made).getByRole('button', { name: 'Done' }));
    expect(document.body.textContent).not.toContain(secret);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Its keys' })).toHaveFocus());

    // The next one starts afresh: "Copied." was about the first.
    makeKey.mockResolvedValue({ secret: secret.replace('test', 'live'), key: aKey({ id: 'k2', mode: 'Live' }) });
    await user.click(screen.getByRole('button', { name: 'Make a live key' }));
    await user.click(screen.getByRole('button', { name: 'Make the key' }));
    expect(await screen.findByRole('region', { name: 'The new live key' })).toBeInTheDocument();
    expect(screen.queryByText('Copied.')).toBeNull();
  });

  it('keeps what was typed when the server refuses a network', async () => {
    makeKey.mockRejectedValue(
      new ApiProblem(422, { status: 422, code: 'rule', title: 'Refused', detail: '“10.1” is not a network range.' }),
    );
    await open(cad(), { canMake: ['Test'] });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Make a test key' }));
    await user.type(screen.getByRole('textbox', { name: /Networks/ }), '10.1');
    await user.click(screen.getByRole('button', { name: 'Make the key' }));
    expect(await screen.findByText(/is not a network range/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Networks/ })).toHaveValue('10.1');
  });

  it('reads the keys again when only the answer was lost', async () => {
    await open(cad(), { canMake: ['Test'] });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Make a test key' }));
    makeKey.mockImplementation(() => {
      keys = { takesKeys: true, canMake: [], keys: [aKey()] };
      return Promise.reject(new TypeError('Failed to fetch'));
    });
    await user.click(screen.getByRole('button', { name: 'Make the key' }));
    expect(await screen.findByText('Could not make the key')).toBeInTheDocument();
    // Behind the dialog, which stays open with what was typed.
    expect(await screen.findByText(/ar_test_0123456789abcdef, ending 9f3a/)).toBeInTheDocument();
  });

  it('replaces a key with its networks filled in, and says when the old one stops', async () => {
    replaceKey.mockResolvedValue({ secret, key: aKey({ id: 'k2' }) });
    const used = aKey({ networks: ['203.0.113.0/24'], lastUsedUtc: '2026-12-02T15:00:00' });
    const { unmount } = await open(cad(), { keys: [used] });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: /^Replace/ }));
    expect(screen.getByText(/old key keeps working for the time/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Replace the key' }));
    expect(await screen.findByRole('region', { name: 'The new test key' })).toBeInTheDocument();
    expect(replaceKey).toHaveBeenCalledExactlyOnceWith(connection.id, 'k1', ['203.0.113.0/24']);
    expect(screen.getByRole('button', { name: /^Replace/ })).toBeDisabled();
    unmount();
  });

  it('says which key stops, as the server does it', async () => {
    const old = aKey();
    const used = aKey({ lastUsedUtc: '2026-12-02T15:00:00' });
    const before = aKey({ id: 'k0', state: 'WorkingUntilReplaced', canReplace: false });
    const said = (key: ConnectionKey, ...others: ConnectionKey[]) =>
      onReplacing({ takesKeys: true, canMake: [], keys: [key, ...others] }, key, 'dispatch');
    // Never used, and yet it works on: somebody who sent it to the wrong place must not think it dead.
    expect(said(old)).toMatch(/^The old key keeps working .* revoke it as well\.$/);
    expect(said(old, { ...before, state: 'Replaced' })).toBe(said(old));
    expect(said(old, { ...before, mode: 'Live' })).toBe(said(old));
    expect(said(used)).toBe(said(old));
    expect(said(used, before)).toBe(`${said(used)} The one before it stops now.`);
    for (const state of ['WorkingUntilReplaced', 'ReplacedWaiting'] as const)
      expect(said(old, { ...before, state })).toMatch(/never used, so it stops now\. The one before it keeps working/);

    await open(cad(), { keys: [old, before] });
    await userEvent.setup().click(screen.getByRole('button', { name: /^Replace/ }));
    expect(screen.getByText(/never used, so it stops now/)).toBeInTheDocument();
  });

  it('asks before it stops a key, and says a refusal', async () => {
    revokeKey.mockResolvedValueOnce(aKey({ state: 'Revoked' }));
    await open(cad(), { keys: [aKey()] });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: /^Revoke/ }));
    await user.click(screen.getByRole('button', { name: 'Keep it' }));
    expect(revokeKey).not.toHaveBeenCalled();
    // Stopping a key moves its connection's version on, which the next change on the connection's page must state.
    connection = { ...connection, version: 2 };
    await user.click(screen.getByRole('button', { name: /^Revoke/ }));
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    const done = await screen.findByText('The test key ending 9f3a is stopped.');
    expect(revokeKey).toHaveBeenCalledExactlyOnceWith(connection.id, 'k1');
    await waitFor(() => expect(client.getQueryData(interfaceKeys.detail(connection.id))).toMatchObject({ version: 2 }));
    // The button that asked goes with the key it was for.
    await waitFor(() => expect(document.activeElement).toContainElement(done));

    revokeKey.mockRejectedValueOnce(
      new ApiProblem(422, { status: 422, code: 'rule', title: 'Refused', detail: 'It has stopped.' }),
    );
    await user.click(screen.getByRole('button', { name: /^Revoke/ }));
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    expect(await screen.findByText('It has stopped.')).toBeInTheDocument();
  });

  it('says that a practice connection’s key works on this server alone', async () => {
    makeKey.mockResolvedValue({ secret, key: aKey() });
    await open(aConnection({ status: 'Test' }), { canMake: ['Test'], keys: [aKey({ state: 'Revoked' })] });
    expect(screen.queryByText('Anywhere')).toBeNull();
    expect(screen.getByText('This server')).toBeInTheDocument();
    expect(screen.getByText(/refused to anything that calls from outside/)).toBeInTheDocument();
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Make a test key' }));
    // A network named here would only shut the practice system itself out.
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(screen.getByText('It works from this server alone.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Make the key' }));
    expect(makeKey).toHaveBeenCalledExactlyOnceWith(connection.id, 'Test', []);
    const made = await screen.findByRole('region', { name: 'The new test key' });
    expect(made).toHaveTextContent('it works for a program on this server, and from nowhere else.');
    expect(made).not.toHaveTextContent('Give it to the people');
  });

  it('offers a reader nothing to change', async () => {
    permissions = ['interface.read'];
    await open(cad(), { canMake: ['Live'], keys: [aKey()] });
    expect(screen.queryByRole('button', { name: /key/ })).toBeNull();
  });

  it('says why there is no key to make', async () => {
    const off = await open(cad({ connector: { ...cadHttps, canGoLive: false } }));
    expect(screen.getByText('This server allows no real traffic with other systems')).toBeInTheDocument();
    off.unmount();

    const file = await open(aCadConnection({ connector: cadFile }), { takesKeys: false });
    expect(screen.getByText('This connection takes no keys')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: /What to tell/ })).toBeNull();
    file.unmount();

    await open(cad({ status: 'Live' }), { canMake: ['Live'], keys: [aKey({ state: 'TestingIsOver' })] });
    expect(screen.getByText('It has no live key that works')).toBeInTheDocument();
  });

  it('says that a replaced key still lets calls in when the one in its place was revoked', async () => {
    const replaced = aKey({
      id: 'k0',
      mode: 'Live',
      lastFour: '1111',
      state: 'WorkingUntilReplaced',
      canReplace: false,
      stopsUtc: '2026-12-04T15:00:00',
    });
    const revoked = aKey({ mode: 'Live', state: 'Revoked', works: false, canReplace: false, canRevoke: false });
    const { unmount } = await open(cad({ status: 'Live' }), { canMake: ['Live'], keys: [revoked, replaced] });
    expect(screen.getByText(/^Only its replaced live key still works, until /)).toBeInTheDocument();
    expect(screen.getByText(/the key ending 1111 is let in until then/)).toBeInTheDocument();
    expect(screen.queryByText(/no live key that works/)).toBeNull();
    expect(keyStep(connection, keys, (utc) => utc.slice(0, 10))).toEqual({
      isDone: false,
      details: [expect.stringMatching(/^Only the replaced live key ending 1111 still works, until /) as string],
    });
    unmount();

    // With its successor in place there is nothing to say, and once it has stopped nothing works.
    const next = await open(cad({ status: 'Live' }), { keys: [aKey({ mode: 'Live' }), replaced] });
    expect(screen.queryByText(/still works, until/)).toBeNull();
    next.unmount();
    await open(cad({ status: 'Live' }), { keys: [revoked, { ...replaced, state: 'Replaced', works: false }] });
    expect(screen.getByText('It has no live key that works')).toBeInTheDocument();
  });

  it('takes a key off the page when it is revoked there', async () => {
    makeKey.mockResolvedValue({ secret, key: aKey() });
    revokeKey.mockResolvedValue(aKey({ state: 'Revoked' }));
    await open(cad(), { canMake: ['Test'], keys: [aKey()] });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Make a test key' }));
    await user.click(screen.getByRole('button', { name: 'Make the key' }));
    await screen.findByRole('region', { name: 'The new test key' });
    await user.click(screen.getByRole('button', { name: /^Revoke/ }));
    await user.click(screen.getByRole('button', { name: 'Revoke' }));
    expect(await screen.findByText('The test key ending 9f3a is stopped.')).toBeInTheDocument();
    expect(document.body.textContent).not.toContain(secret);
  });

  it('says that the practice dispatch system has the key already', async () => {
    makeKey.mockResolvedValue({ secret, key: aKey() });
    await open(aConnection({ connectorKey: 'northline-cad' }), { canMake: ['Test'] });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Make a test key' }));
    await user.click(screen.getByRole('button', { name: 'Make the key' }));
    expect(await screen.findByText(/on this server has it already/)).toBeInTheDocument();
  });

  it('says that a connection we send on works without a key, and what one is for', async () => {
    const { container } = await open(
      aConnection({ name: 'County jail', connectorKey: 'county-jail', connector: countyJail, status: 'Live' }),
      { canMake: ['Live'] },
    );
    expect(screen.getByText('It has no live key, and works without one')).toBeInTheDocument();
    expect(screen.getByText(/send back: booking number and custody status\./)).toBeInTheDocument();
    expect(
      screen.getByText(`POST ${window.location.origin}/api/v1/systems/messages/custody-status`),
    ).toBeInTheDocument();
    expect(screen.queryByText(/messages\/arrest-/)).toBeNull();
    expect(screen.getByText(/nothing else of the message is kept/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('warns when the live key of a connection we send on stopped: they send with it, and are not let in', async () => {
    await open(
      aConnection({ name: 'County jail', connectorKey: 'county-jail', connector: countyJail, status: 'Live' }),
      { canMake: ['Live'], keys: [aKey({ mode: 'Live', state: 'Revoked', stateLabel: 'Revoked' })] },
    );
    expect(screen.getByText('It has no live key that works')).toBeInTheDocument();
    expect(screen.queryByText('It has no live key, and works without one')).toBeNull();
  });

  it('reads networks one a line or parted by commas, and nothing from blanks', () => {
    expect(typedNetworks(' 203.0.113.0/24,\n198.51.100.7 \n\n')).toEqual(['203.0.113.0/24', '198.51.100.7']);
    expect(typedNetworks('  \n')).toEqual([]);
  });
});
