// Signing out with a form's input unsaved (the pre-existing bug of #669: the page ended on the router's error page,
// because a screen rendered once more with no session). The header's "Sign out" lets the screen ask first, in its own
// words, while the session is still open; once the session has ended, sign-in shows without asking (auth/session.ts).
// Another user signing in loads the app afresh, hidden first and asking nothing (#672's follow-up).
import { useState } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createBrowserHistory,
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
  type RouterHistory,
} from '@tanstack/react-router';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { agencySettingsQuery } from '../api/agency';
import { ApiProblem } from '../api/problems';
import {
  sessionQuery,
  showSignIn,
  signInOptionsQuery,
  startAfreshForAnotherUser,
  useCurrentUser,
  type CurrentUser,
} from '../auth/session';
import { sessionEvents } from '../auth/sessionEvents';
import { lockedNavigationBlocker } from '../auth/sessionLock';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { TextField } from '../components/fields';
import { resetUnsavedChangesForTests, useUnsavedGuard } from '../components/useUnsavedGuard';
import { flush, harness, minute, status } from '../test/sessionLockHarness';
import { TestChannel } from '../test/testChannel';
import { maintenanceNoticeQuery } from './maintenanceNotice';

vi.stubGlobal('BroadcastChannel', TestChannel);
vi.mock('../theme/preferences', () => ({
  usePreferences: () => ({ theme: 'system', density: 'standard' }),
  setTheme: vi.fn(),
  setDensity: vi.fn(),
}));
// The shell starts the idle lock on the test's clock and server.
let lockHarness: ReturnType<typeof harness>;
vi.mock('../auth/sessionLock', async (original) => {
  const actual = await original<typeof import('../auth/sessionLock')>();
  return { ...actual, startSessionLock: () => actual.startSessionLock(lockHarness.deps) };
});

const { AppShell } = await import('./AppShell');

/** A create form that asks before the user leaves with typing unsaved, as the screens do (IncidentCreateScreen). */
function NewReport() {
  const user = useCurrentUser();
  const [text, setText] = useState('');
  const blocker = useUnsavedGuard(text !== '');
  return (
    <>
      <h1>New report by {user.displayName}</h1>
      <TextField label="Narrative" value={text} onChange={setText} />
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without creating the report?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        What you typed here is not saved anywhere.
      </ConfirmDialog>
    </>
  );
}

const signOutCalls = () =>
  vi
    .mocked(fetch)
    .mock.calls.filter(([request]) => request instanceof Request && request.url.endsWith('/api/v1/auth/sign-out'));

function mount(history: RouterHistory = createMemoryHistory({ initialEntries: ['/app/incidents/new'] })) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.endsWith('/api/v1/auth/antiforgery'))
        return Response.json({ headerName: 'RequestVerificationToken', requestToken: 'token' });
      if (url.endsWith('/api/v1/auth/sign-out')) return new Response(null, { status: 204 });
      return Response.json({ status: 404, code: 'not-found' }, { status: 404 });
    }),
  );
  const root = createRootRoute({ component: () => <Outlet /> });
  const signIn = createRoute({ getParentRoute: () => root, path: '/sign-in', component: () => <h1>Sign in</h1> });
  const signedIn = createRoute({
    getParentRoute: () => root,
    id: 'signed-in',
    component: () => (
      <AppShell>
        <Outlet />
      </AppShell>
    ),
  });
  const list = createRoute({ getParentRoute: () => signedIn, path: '/incidents', component: () => <h1>Incidents</h1> });
  const create = createRoute({ getParentRoute: () => signedIn, path: '/incidents/new', component: NewReport });
  const router = createRouter({
    routeTree: root.addChildren([signIn, signedIn.addChildren([list, create])]),
    basepath: '/app',
    history,
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  // As main.tsx wires it: the lock's blocker first, then the session's news.
  router.history.block(lockedNavigationBlocker);
  sessionEvents.connect({
    onSignedOut: (reason) => showSignIn(client, router, reason),
    onUserChanged: () => startAfreshForAnotherUser(client),
    onAgencyChanged: () => {},
  });
  sessionEvents.setUser(undefined);
  sessionEvents.setUser('user-a', 'agency-a');
  client.setQueryData(sessionQuery.queryKey, {
    userId: 'user-a',
    displayName: 'Pat Officer',
    email: 'pat@example.com',
    agencyId: 'agency-a',
    permissions: ['records.read'],
    roles: ['Supervisor'],
    roleNames: ['Shift supervisor'],
    isDemoUser: false,
    switchedOffModules: [],
  } as unknown as CurrentUser);
  client.setQueryData(agencySettingsQuery.queryKey, { agencyName: 'Demo PD', timeZoneId: 'America/Chicago' } as never);
  client.setQueryData(maintenanceNoticeQuery.queryKey, null);
  client.setQueryData(signInOptionsQuery.queryKey, { demoSignIn: false } as never);
  render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return { router, client };
}

/** Opens the form and types into it, so leaving asks first. */
async function typeIntoForm() {
  const user = userEvent.setup();
  expect(await screen.findByRole('heading', { level: 1, name: 'New report by Pat Officer' })).toBeInTheDocument();
  await user.type(screen.getByRole('textbox', { name: 'Narrative' }), 'Typed, never saved.');
  return user;
}

const headerSignOut = () => screen.getByRole('button', { name: 'Sign out' });

/** Closing the tab, or any full page load: true when something asks first (the browser's own "Leave site?"). */
function closing() {
  const event = new Event('beforeunload', { cancelable: true });
  window.dispatchEvent(event);
  return event.defaultPrevented;
}

beforeEach(() => {
  lockHarness = harness([status(30 * minute)]);
});

afterEach(() => {
  sessionEvents.setUser(undefined);
  resetUnsavedChangesForTests();
  vi.unstubAllGlobals();
  vi.stubGlobal('BroadcastChannel', TestChannel);
});

describe("the header's Sign out with a form's input unsaved", () => {
  it("asks first in the screen's own words, and Cancel keeps the page, its input and the session", async () => {
    const { router, client } = mount();
    const user = await typeIntoForm();

    await user.click(headerSignOut());
    const prompt = await screen.findByRole('alertdialog', { name: 'Leave without creating the report?' });
    // Asked while the session is still open: nothing has been sent yet.
    expect(signOutCalls()).toHaveLength(0);

    await user.click(within(prompt).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(screen.getByRole('textbox', { name: 'Narrative' })).toHaveValue('Typed, never saved.');
    expect(router.state.location.pathname).toBe('/incidents/new');
    expect(client.getQueryData(sessionQuery.queryKey)).toMatchObject({ userId: 'user-a' });
    expect(sessionEvents.currentUserId).toBe('user-a');

    // Nothing waits behind the Cancel: a navigation while the input is unsaved asks again and signs nobody out, and
    // one the form lets go goes ahead.
    act(() => void router.navigate({ to: '/incidents' }));
    const again = await screen.findByRole('alertdialog', { name: 'Leave without creating the report?' });
    await user.click(within(again).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(signOutCalls()).toHaveLength(0);
    await user.clear(screen.getByRole('textbox', { name: 'Narrative' }));
    await act(() => router.navigate({ to: '/incidents' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Incidents' })).toBeInTheDocument();
    expect(signOutCalls()).toHaveLength(0);
    expect(sessionEvents.currentUserId).toBe('user-a');
  });

  it('signs out on Leave and shows sign-in, asking nothing more', async () => {
    const { router, client } = mount();
    const user = await typeIntoForm();

    await user.click(headerSignOut());
    const prompt = await screen.findByRole('alertdialog', { name: 'Leave without creating the report?' });
    await user.click(within(prompt).getByRole('button', { name: 'Leave' }));

    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/sign-in');
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(screen.queryByText('Something went wrong!')).toBeNull();
    expect(signOutCalls()).toHaveLength(1);
    expect(client.getQueryData(sessionQuery.queryKey)).toBeNull();
    expect(sessionEvents.currentUserId).toBeUndefined();
  });
});

describe("the header's Sign out and closing the tab", () => {
  it('leaves nothing that asks before the tab closes once a Cancel was followed by the input going', async () => {
    window.history.replaceState(null, '', '/app/incidents/new');
    const history = createBrowserHistory();
    try {
      mount(history);
      const user = await typeIntoForm();
      // The form asks before the tab closes while its input is unsaved (the browser's own "Leave site?").
      expect(closing()).toBe(true);

      await user.click(headerSignOut());
      const prompt = await screen.findByRole('alertdialog', { name: 'Leave without creating the report?' });
      await user.click(within(prompt).getByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
      await user.clear(screen.getByRole('textbox', { name: 'Narrative' }));
      // The sign-out's own blocker, still waiting for the next navigation, never asks on closing the tab.
      expect(closing()).toBe(false);
    } finally {
      history.destroy();
      window.history.replaceState(null, '', '/');
    }
  });
});

describe('signing out with nothing to ask, or once the session has ended', () => {
  it('signs out at once from the header when nothing is unsaved', async () => {
    const { router } = mount();
    const user = userEvent.setup();
    await screen.findByRole('heading', { level: 1, name: 'New report by Pat Officer' });

    await user.click(headerSignOut());
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/sign-in');
    // Whoever signs in next asked for no page: they start on their own starting screen.
    expect(router.state.location.search).toEqual({});
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(signOutCalls()).toHaveLength(1);
  });

  it("shows sign-in without the screen's prompt when the session ended by itself, and comes back to the page", async () => {
    const { client, router } = mount();
    await typeIntoForm();

    // A request answered "unauthenticated": the session ended (another tab, the classic view, its absolute limit).
    act(() =>
      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'unauthenticated' }), '/api/v1/incidents'),
    );
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(router.state.location.search).toEqual({ returnTo: window.location.pathname });
    expect(screen.queryByText('Something went wrong!')).toBeNull();
    expect(client.getQueryData(sessionQuery.queryKey)).toBeNull();
    // This page did not sign out itself: the session was already gone.
    expect(signOutCalls()).toHaveLength(0);
  });

  it('closes a prompt the header opened when the session ends meanwhile, and signs nobody out a second time', async () => {
    mount();
    const user = await typeIntoForm();
    await user.click(headerSignOut());
    await screen.findByRole('alertdialog', { name: 'Leave without creating the report?' });

    act(() =>
      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'unauthenticated' }), '/api/v1/incidents'),
    );
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(signOutCalls()).toHaveLength(0);
  });

  it('signs out from the lock screen with input unsaved under it, opening no prompt over the cover', async () => {
    const { router } = mount();
    const user = await typeIntoForm();
    await act(flush);

    // The session locks: the cover comes up over the page, which keeps its input under it.
    lockHarness.deps.readStatus.mockResolvedValue(status(0, 'locked'));
    act(() =>
      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/incidents'),
    );
    const lock = await screen.findByRole('dialog', { name: 'Session locked' });

    await user.click(within(lock).getByRole('button', { name: 'Sign out' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Sign in' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/sign-in');
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(screen.queryByRole('dialog', { name: 'Session locked' })).toBeNull();
    expect(screen.queryByText('Something went wrong!')).toBeNull();
    expect(signOutCalls()).toHaveLength(1);
  });
});

describe("another user signed in, with a form's input unsaved", () => {
  // What the page was like at the moment it began to load afresh.
  async function startedAfresh(news: () => void) {
    window.history.replaceState(null, '', '/app/incidents/new');
    const history = createBrowserHistory();
    try {
      const { client } = mount(history);
      await typeIntoForm();
      expect(closing()).toBe(true);
      // A screen's title may name a person or a record (NameScreen, the incident screen).
      document.title = 'Pat Example · Names · Authority Records';
      const loads: { href: string; hidden: boolean; title: string; asks: boolean }[] = [];
      const assign = vi.fn((href: string) =>
        loads.push({
          href,
          hidden: document.documentElement.style.visibility === 'hidden',
          title: document.title,
          asks: closing(),
        }),
      );
      vi.stubGlobal('location', { ...window.location, assign, origin: window.location.origin });

      act(news);

      return { loads, client };
    } finally {
      history.destroy();
      document.documentElement.style.visibility = '';
      document.title = '';
      window.history.replaceState(null, '', '/');
    }
  }

  it('loads /app/ afresh when another tab signs in as someone else, hidden first and with no "Leave site?"', async () => {
    const other = new TestChannel('authority-records-session');
    try {
      const { loads, client } = await startedAfresh(() => {
        // Another tab's sign-in (session.ts, startSession).
        other.postMessage({ type: 'signed-in', userId: 'user-b' });
        TestChannel.deliverAll();
      });

      // One load, of /app/, with the page already hidden, its title the app's, and nothing left to ask before it goes:
      // with nobody there to answer a "Leave site?", it would keep the first user's page on show for the second.
      expect(loads).toEqual([{ href: '/app/start', hidden: true, title: 'Authority Records', asks: false }]);
      expect(screen.queryByRole('alertdialog')).toBeNull();
      expect(client.getQueryData(sessionQuery.queryKey)).toBeUndefined();
      expect(signOutCalls()).toHaveLength(0);
    } finally {
      other.close();
    }
  });

  it('does the same when /auth/me names someone else than the user the page loaded for', async () => {
    const { loads, client } = await startedAfresh(() => {
      sessionEvents.setUser('user-b', 'agency-a');
    });

    expect(loads).toEqual([{ href: '/app/start', hidden: true, title: 'Authority Records', asks: false }]);
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(client.getQueryData(sessionQuery.queryKey)).toBeUndefined();
  });
});
