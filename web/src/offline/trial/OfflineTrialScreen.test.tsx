// The trial's page (roadmap 3.10, PR 4): who sees it, who may set it up, and what a tester goes through. The browser's parts (the
// worker, the prompt, the store) are stood in for here; the real ones run in e2e/offline-trial.spec.ts.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { Permissions } from '../../auth/permissions';
import { sessionQuery, type CurrentUser } from '../../auth/session';
import * as device from './device';
import { OfflineTrialScreen, type OfflineTrialSearch } from './OfflineTrialScreen';
import * as passkey from './passkey';
import type { MadePasskey } from './passkey';
import * as trialStore from './trialStore';
import type { Trial } from './trialStore';

vi.mock('./device');
vi.mock('./trialStore');
vi.mock('./passkey', async (original) => ({
  ...(await original<typeof passkey>()),
  makePasskey: vi.fn(),
  askPasskey: vi.fn(),
}));

const administrator = {
  userId: 'user-a',
  displayName: 'Ada Administrator',
  email: 'ada@example.com',
  isDemoUser: false,
  permissions: [Permissions.adminUsers],
} as unknown as CurrentUser;

const made: MadePasskey = {
  id: Uint8Array.from([1, 2, 3]),
  kind: 'device',
  salt: Uint8Array.from([4, 5, 6]),
  attachment: 'platform',
  transports: ['internal'],
  algorithm: 'ES256',
  prf: 'secret promised',
};
const secret = (first = 1) => Uint8Array.from({ length: 32 }, (_, i) => first + i);

/** What the device keeps, as the real store does: a copy, never the page's own object. */
let kept: Trial | undefined;

beforeEach(() => {
  kept = undefined;
  vi.mocked(trialStore.readTrial).mockImplementation(() => Promise.resolve(kept));
  vi.mocked(trialStore.startTrial).mockImplementation((trial) => {
    kept ??= trial;
    return Promise.resolve(kept);
  });
  vi.mocked(trialStore.changeTrial).mockImplementation((change) => {
    kept = kept && change(kept);
    return Promise.resolve(kept);
  });
  vi.mocked(trialStore.removeTrial).mockImplementation(() => {
    kept = undefined;
    return Promise.resolve();
  });
  vi.mocked(device.askServer).mockResolvedValue({ state: 'on', revision: 'abc1234' });
  vi.mocked(device.browserFacts).mockResolvedValue([{ label: 'Browser', value: 'A browser 1.0' }]);
  vi.mocked(device.canKeepApp).mockReturnValue(true);
  vi.mocked(device.keepApp).mockResolvedValue();
  vi.mocked(device.dropApp).mockResolvedValue();
  vi.mocked(device.askToKeep).mockResolvedValue(true);
  vi.mocked(device.answeredByWorker).mockReturnValue(false);
  vi.mocked(device.pageSource).mockResolvedValue(undefined);
  vi.mocked(device.runsInstalled).mockReturnValue(false);
  vi.mocked(device.offerInstall).mockReturnValue(() => {});
  vi.mocked(passkey.makePasskey).mockResolvedValue(made);
  vi.mocked(passkey.askPasskey).mockImplementation(() => Promise.resolve(secret()));
  // The idle clock's read finds nobody signed in; its comparison is tried in the browser.
  vi.stubGlobal(
    'fetch',
    vi.fn(() => Promise.resolve(new Response('{}', { status: 401 }))),
  );
});
afterEach(() => {
  vi.unstubAllGlobals();
  vi.clearAllMocks();
});

async function show(user: CurrentUser | null = administrator, search: OfflineTrialSearch = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(sessionQuery.queryKey, user);
  client.setQueryDefaults(sessionQuery.queryKey, { staleTime: Infinity });
  const root = createRootRoute({ component: Outlet });
  const page = createRoute({
    getParentRoute: () => root,
    path: '/offline-trial',
    component: () => <OfflineTrialScreen {...search} onIdleRead={() => {}} />,
  });
  const signIn = createRoute({ getParentRoute: () => root, path: '/sign-in', component: () => <h1>Sign in</h1> });
  const router = createRouter({
    routeTree: root.addChildren([page, signIn]),
    history: createMemoryHistory({ initialEntries: ['/offline-trial'] }),
  });
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router as never} />
    </QueryClientProvider>,
  );
  await waitFor(() => expect(screen.queryByText(/Checking this device/)).toBeNull());
  await screen.findByRole('heading', { level: 1 });
  return { ...view, client };
}

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const results = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: 'Everything this page saw' }).value;

async function setUp() {
  const user = userEvent.setup();
  const view = await show();
  await user.click(button('Set up this device'));
  await screen.findByRole('heading', { name: '1. Make a passkey' });
  return { user, ...view };
}

async function lockSentence(user: ReturnType<typeof userEvent.setup>, sentence = 'A made-up sentence') {
  await user.click(button('Make the passkey'));
  await user.type(await screen.findByRole('textbox', { name: 'A sentence, nothing real' }), sentence);
  await user.click(button('Lock it'));
  await screen.findByText(/^Locked\./);
}

describe('where the trial is switched off', () => {
  it('is no page of the app, and puts nothing on the device', async () => {
    vi.mocked(device.askServer).mockResolvedValue({ state: 'off' });
    await show();
    expect(screen.getByRole('heading', { level: 1, name: /not found/i })).toBeInTheDocument();
    expect(device.offerInstall).not.toHaveBeenCalled();
    expect(device.keepApp).not.toHaveBeenCalled();
  });

  it('still lets a device that has it copy the results and take it off', async () => {
    const { user, unmount } = await setUp();
    unmount();
    vi.mocked(device.askServer).mockResolvedValue({ state: 'off' });
    await show();
    expect(screen.getByText('The trial is switched off at the server')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: '1. Make a passkey' })).toBeNull();
    expect(results()).toContain('has switched the trial off');
    await user.click(button('Remove the trial from this device'));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Remove it' }));
    expect(await screen.findByText(/^The trial is off this device\./)).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1 })).toHaveFocus();
    expect(screen.queryByRole('button')).toBeNull();
    expect(device.dropApp).toHaveBeenCalled();
    expect(kept).toBeUndefined();
  });
});

it('says what the set-up and the removal did, and leaves the focus on the page', async () => {
  const { user } = await setUp();
  expect(screen.getByText('This device is set up. Go on with step 1.')).toBeInTheDocument();
  expect(screen.getByRole('heading', { level: 1 })).toHaveFocus();
  await user.click(button('Remove the trial from this device'));
  await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Remove it' }));
  expect(await screen.findByText(/^The trial is off this device\./)).toBeInTheDocument();
  expect(screen.getByRole('heading', { level: 1 })).toHaveFocus();
  expect(button('Set up this device')).toBeEnabled();
  expect(results()).toContain('The trial is not set up on this device.');
  expect(results()).not.toContain('Set up in a browser tab');
});

describe('who may set it up', () => {
  it.each([
    ['somebody with no administrator’s permission', { ...administrator, permissions: [] }],
    ['a demo visitor, whatever the role', { ...administrator, isDemoUser: true }],
  ])('not %s', async (_, user) => {
    await show(user as CurrentUser);
    expect(screen.getByText(/Only an administrator can set up the trial/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Set up this device' })).toBeNull();
  });

  it('nobody before signing in, and the sign-in comes back here', async () => {
    await show(null);
    expect(screen.getByRole('link', { name: 'Sign in as an administrator' })).toHaveAttribute(
      'href',
      '/sign-in?returnTo=%2Fapp%2Foffline-trial',
    );
  });

  it('nobody where the server can’t be reached and nothing is on the device', async () => {
    vi.mocked(device.askServer).mockResolvedValue({ state: 'unreachable' });
    await show();
    expect(screen.getByText('Nothing of the trial is on this device')).toBeInTheDocument();
  });

  it('says what went wrong when the browser refuses', async () => {
    vi.mocked(device.keepApp).mockRejectedValue(new Error('The browser could not keep the app’s files.'));
    const user = userEvent.setup();
    await show();
    await user.click(button('Set up this device'));
    expect(await screen.findByRole('alert')).toHaveTextContent('could not keep the app’s files');
    expect(kept).toBeUndefined();
    expect(button('Set up this device')).toBeEnabled();

    // A refusal is an answer too: it can be copied, with what the browser says of itself, and stays when the next try works.
    expect(results()).toMatch(/Browser: A browser 1\.0[^]*could not be set up\. Error: The browser could not keep/);
    vi.mocked(device.keepApp).mockResolvedValue();
    await user.click(button('Set up this device'));
    await screen.findByRole('heading', { name: '1. Make a passkey' });
    expect(results()).toContain('could not keep the app’s files');
  });
});

describe('a store that refuses', () => {
  const full = () => new DOMException('No room.', 'QuotaExceededError');

  it('leaves nothing of a set-up that failed half way, for which there would be no button', async () => {
    vi.mocked(trialStore.startTrial).mockRejectedValue(new DOMException('No such key.', 'DataCloneError'));
    const user = userEvent.setup();
    await show();
    await user.click(button('Set up this device'));
    expect(await screen.findByRole('alert')).toHaveTextContent('DataCloneError: No such key.');
    expect(device.dropApp).toHaveBeenCalled();
    expect(trialStore.removeTrial).toHaveBeenCalled();
    expect(results()).toContain('DataCloneError: No such key.');
  });

  it('takes nothing off a device that another tab set up meanwhile', async () => {
    const user = userEvent.setup();
    await show();
    kept = { setUpAt: 1, signingKey: {} as CryptoKeyPair, passkeys: [], events: [] };
    vi.mocked(device.keepApp).mockRejectedValue(new Error('The browser could not keep the app’s files.'));
    await user.click(button('Set up this device'));
    await screen.findByRole('alert');
    expect(device.dropApp).not.toHaveBeenCalled();
    expect(trialStore.removeTrial).not.toHaveBeenCalled();
  });

  it('shows the other tab’s trial where that one was set up first', async () => {
    const user = userEvent.setup();
    await show();
    kept = { setUpAt: 1, signingKey: {} as CryptoKeyPair, passkeys: [made], events: [] };
    await user.click(button('Set up this device'));
    expect(await screen.findByRole('group', { name: 'Passkey 1: This device' })).toBeInTheDocument();
  });

  it('says so where another tab took the trial off the device meanwhile, and that nothing was kept', async () => {
    const { user } = await setUp();
    kept = undefined;
    await user.click(button('Make the passkey'));
    expect(
      await screen.findByText(/^The trial was taken off this device meanwhile, and nothing more was kept\./),
    ).toBeInTheDocument();
    expect(screen.queryByText(/The passkey was made\./)).toBeNull();
    expect(screen.queryByRole('heading', { name: '1. Make a passkey' })).toBeNull();
    expect(button('Set up this device')).toBeEnabled();
  });

  it('says so when a passkey was made and can’t be kept', async () => {
    const { user } = await setUp();
    vi.mocked(trialStore.changeTrial).mockRejectedValue(full());
    await user.click(button('Make the passkey'));
    expect(await screen.findByRole('alert')).toHaveTextContent(
      /passkey was made, and the browser refused to keep .*QuotaExceededError.*Delete the passkey/,
    );
    expect(button('Make the passkey')).toBeEnabled();
  });
});

describe('the idle clock', () => {
  const sessionSays = (nowUtc: string, lockAtUtc: string) =>
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.resolve(Response.json({ state: 'active', nowUtc, lockAtUtc }))),
    );

  it.each([
    ['counted as activity (the lock moved 20.0 s)', '2026-12-28T12:30:20Z'],
    ['did NOT count as activity', '2026-12-28T12:30:00Z'],
  ])('says that opening the page %s', async (said, lockAtUtc) => {
    sessionSays('2026-12-28T12:00:20Z', lockAtUtc);
    await show(administrator, { idle: '2026-12-28T12:30:00Z' });
    expect(await screen.findByText(`Opening the page without the app’s worker ${said}.`)).toBeInTheDocument();
    expect(results()).toContain(said);
  });

  it('compares nothing where the session was locked before the page was opened again', async () => {
    sessionSays('2026-12-28T12:40:00Z', '2026-12-28T13:10:00Z');
    await show(administrator, { idle: '2026-12-28T12:30:00Z' });
    expect(await screen.findByText(/^The session had locked before the page was opened again/)).toBeInTheDocument();
    expect(results()).not.toContain('counted as activity');
  });
});

describe('locking and unlocking', () => {
  it.each(['not offered', 'not mentioned'] as const)(
    'warns of a passkey whose secret the browser has %s',
    async (prf) => {
      vi.mocked(passkey.makePasskey).mockResolvedValue({ ...made, prf });
      const { user } = await setUp();
      await user.click(button('Make the passkey'));
      expect(await screen.findByText(/does not say that it gives a secret/)).toBeInTheDocument();
    },
  );

  it('opens the sentence with the passkey, and keeps only its sealed form', async () => {
    const { user, client } = await setUp();
    await lockSentence(user);
    expect(screen.queryByText('A made-up sentence')).toBeNull();
    await user.click(button('Unlock'));
    expect(await screen.findByText('A made-up sentence')).toBeInTheDocument();
    expect(await screen.findByText(/^Unlocked\./)).toBeInTheDocument();
    await waitFor(() => expect(results()).toMatch(/unlock WORKED; .*the signing key was kept and works/));

    // Neither the sentence nor the secret is in what goes to the project, on the device, or in the page's caches.
    const everywhere =
      results() +
      JSON.stringify(kept) +
      JSON.stringify(
        client
          .getQueryCache()
          .getAll()
          .map((q) => q.state.data),
      );
    expect(everywhere).not.toContain('made-up sentence');
    expect(new TextDecoder().decode(kept?.passkeys[0]?.sentence?.text)).not.toContain('made-up');
    expect(everywhere).not.toContain([...secret()].join());
  });

  it('says so when the passkey gives another secret', async () => {
    const { user } = await setUp();
    await lockSentence(user);
    vi.mocked(passkey.askPasskey).mockImplementation(() => Promise.resolve(secret(2)));
    await user.click(button('Unlock'));
    expect(await screen.findByText(/another secret than before, and the sentence did not open/)).toBeInTheDocument();
    await waitFor(() => expect(results()).toContain('unlock FAILED: another secret than before'));
  });

  it('says so when the passkey gives none', async () => {
    const { user } = await setUp();
    await lockSentence(user);
    vi.mocked(passkey.askPasskey).mockResolvedValue(undefined);
    await user.click(button('Unlock'));
    expect(await screen.findByText(/^The passkey answered, and gave no secret/)).toBeInTheDocument();
    await waitFor(() => expect(results()).toMatch(/unlock FAILED: the passkey answered in .* and gave no secret/));
  });

  it('writes down a prompt that did not complete, with whether the server could be reached', async () => {
    const { user } = await setUp();
    await lockSentence(user);
    vi.mocked(device.askServer).mockResolvedValue({ state: 'unreachable' });
    vi.mocked(passkey.askPasskey).mockRejectedValue(new DOMException('Not allowed.', 'NotAllowedError'));
    await user.click(button('Unlock'));
    expect(await screen.findByText(/The prompt did not complete/)).toBeInTheDocument();
    await waitFor(() =>
      expect(results()).toMatch(/unlock FAILED after .*NotAllowedError: Not allowed\.; the server can’t be reached/),
    );
  });

  it('writes down that the device was restarted, once', async () => {
    const { user } = await setUp();
    await lockSentence(user);
    await user.click(screen.getByRole('checkbox', { name: /I restarted the device/ }));
    await user.click(button('Unlock'));
    await waitFor(() => expect(results()).toContain('the device was restarted before this'));
    await user.click(button('Unlock'));
    await waitFor(() => expect(results()).toContain('no restart before this'));
  });
});

it('writes a line for each opening, and where the page came from', async () => {
  const { unmount } = await setUp();
  unmount();
  vi.mocked(device.askServer).mockResolvedValue({ state: 'unreachable' });
  vi.mocked(device.answeredByWorker).mockReturnValue(true);
  vi.mocked(device.pageSource).mockResolvedValue({ from: 'device', because: 'not reached' });
  vi.mocked(device.runsInstalled).mockReturnValue(true);
  await show(null, { from: 'home' });
  await waitFor(() =>
    expect(results()).toContain(
      'Page opened as the installed app, at the app’s own start address; it came from this device (not reached); the server can’t be reached',
    ),
  );
});

it('has no accessibility violations, before and after the set-up', async () => {
  const before = await show();
  expect((await axe(before.container)).violations).toEqual([]);
  before.unmount();
  const { container, user } = await setUp();
  await lockSentence(user);
  expect((await axe(container)).violations).toEqual([]);
});
