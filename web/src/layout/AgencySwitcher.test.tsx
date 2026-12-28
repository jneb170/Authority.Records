// The header's agency in the signed-in shell (classic B0, D16), a link that names its agency (D21) and the not-found
// sentence (D20), with the API replaced. The server decides every switch; the shell asks first, never switches while
// this tab is editing, and starts afresh only after the server agreed.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { act, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import { agencySettingsQuery } from '../api/agency';
import { forgetAntiforgeryToken } from '../api/client';
import { followAgencyChange, page, resetActiveAgencyForTests } from '../auth/activeAgency';
import { TemporaryPassword } from '../components/TemporaryPassword';
import { sessionQuery, signInOptionsQuery, type CurrentUser } from '../auth/session';
import { sessionEvents } from '../auth/sessionEvents';
import { resetUnsavedChangesForTests, useReportUnsaved } from '../components/useUnsavedGuard';
import { lockEvents } from '../locks/lockEvents';
import { maintenanceNoticeQuery } from './maintenanceNotice';
import { NotFoundScreen } from './NotFoundScreen';
import { useShortcuts } from './shortcuts';

vi.mock('../theme/preferences', () => ({
  usePreferences: () => ({ theme: 'system', density: 'standard' }),
  setTheme: vi.fn(),
  setDensity: vi.fn(),
}));

const { AppShell } = await import('./AppShell');

const first = { id: 'aaaaaaaa-1111-4111-8111-111111111111', name: 'First PD', code: 'FPD', isHome: true };
const second = { id: 'bbbbbbbb-2222-4222-8222-222222222222', name: 'Second PD', code: 'SPD', isHome: false };
const elsewhere = 'cccccccc-3333-4333-8333-333333333333';

function userIn(agencies: (typeof first)[]): CurrentUser {
  return {
    userId: 'u',
    displayName: 'Pat Officer',
    email: 'pat@example.com',
    permissions: ['records.read', 'name.read'],
    roles: ['Officer'],
    roleNames: ['Officer'],
    isDemoUser: false,
    switchedOffModules: [],
    agencyId: first.id,
    agencyName: first.name,
    homeAgencyId: first.id,
    agencies,
  } as unknown as CurrentUser;
}

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });

// What happened, in order: the request, the cache, the broadcast, the load (D16).
let order: string[];
let switchAnswer: () => Response;
const switches: unknown[] = [];

beforeEach(() => {
  order = [];
  switches.length = 0;
  switchAnswer = () => json(200, { ...userIn([first, second]), agencyId: second.id, agencyName: second.name });
  forgetAntiforgeryToken();
  resetActiveAgencyForTests();
  resetUnsavedChangesForTests();
  sessionEvents.setUser(undefined);
  sessionEvents.setUser('u', first.id);
  vi.spyOn(page, 'load').mockImplementation(() => void order.push('load'));
  vi.spyOn(sessionEvents, 'announceAgencyChanged').mockImplementation(() => void order.push('broadcast'));
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
      const path = new URL(request.url, 'http://localhost').pathname;
      if (path === '/api/v1/auth/antiforgery') return json(200, { headerName: 'X-CSRF', requestToken: 't' });
      if (path === '/api/v1/auth/active-agency' && request.method === 'PUT') {
        order.push('request');
        switches.push(await request.json());
        return switchAnswer();
      }
      return json(404, { code: 'not-found', status: 404 });
    }),
  );
});
// Ends editing under a lock a test began, should it fail before it does.
let done = () => {};
afterEach(() => {
  done();
  done = () => {};
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

// A screen that edits with the page's hotkeys, as the record editors do.
const editorActions = { save: vi.fn(), release: vi.fn() };
function Editor() {
  useShortcuts(editorActions);
  return <h1>Editor</h1>;
}

function mountAt(initialPath: string, user: CurrentUser) {
  const root = createRootRoute({
    component: () => (
      <AppShell>
        <Outlet />
      </AppShell>
    ),
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <h1>Home</h1> });
  const names = createRoute({ getParentRoute: () => root, path: '/names', component: () => <h1>Names</h1> });
  const missing = createRoute({ getParentRoute: () => root, path: '/missing', component: () => <NotFoundScreen /> });
  const editor = createRoute({ getParentRoute: () => root, path: '/editor', component: Editor });
  const router = createRouter({
    routeTree: root.addChildren([home, names, missing, editor]),
    basepath: '/app',
    history: createMemoryHistory({ initialEntries: [initialPath] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(sessionQuery.queryKey, user);
  client.setQueryData(agencySettingsQuery.queryKey, {
    agencyName: 'First PD',
    hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
    timeZoneId: 'America/Chicago',
    timeDisplayFormat: '24h',
  } as never);
  client.setQueryData(maintenanceNoticeQuery.queryKey, null);
  client.setQueryData(signInOptionsQuery.queryKey, { demoSignIn: false } as never);
  const clear = vi.spyOn(client, 'clear').mockImplementation(() => void order.push('clear'));
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return { router, client, clear, ...view };
}

const agencySelect = () => screen.getByRole('button', { name: /Agency/ });

describe('the header for a user of one agency', () => {
  it("shows the agency's name from /auth/me and no selector", async () => {
    mountAt('/app/', userIn([first]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    const header = screen.getByRole('banner');
    expect(within(header).getByText('First PD')).toBeInTheDocument();
    expect(within(header).queryByRole('button', { name: /Agency/ })).toBeNull();
  });
});

describe('the agency selector (D16)', () => {
  it("lists the user's agencies with the active one chosen, and has no accessibility violations", async () => {
    const user = userEvent.setup();
    const { container } = mountAt('/app/', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(agencySelect()).toHaveTextContent('First PD');
    expect((await axe(container)).violations).toEqual([]);

    await user.click(agencySelect());
    const options = within(await screen.findByRole('listbox')).getAllByRole('option');
    expect(options.map((o) => o.textContent)).toEqual(['First PD', 'Second PD']);
  });

  it('asks first, then sends the request, clears the cache, tells the other tabs and loads the user’s start, in that order', async () => {
    const user = userEvent.setup();
    const { container } = mountAt('/app/names', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Names' });

    await user.click(agencySelect());
    await user.click(await screen.findByRole('option', { name: 'Second PD' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Switch to Second PD?' });
    expect(order).toEqual([]); // nothing sent before the confirmation
    expect((await axe(container.ownerDocument.body)).violations).toEqual([]);

    await user.click(within(dialog).getByRole('button', { name: 'Switch agency' }));
    await waitFor(() => expect(order).toEqual(['request', 'clear', 'broadcast', 'load']));
    expect(switches).toEqual([{ agencyId: second.id }]);
    expect(page.load).toHaveBeenCalledWith('/app/start');
    expect(sessionEvents.announceAgencyChanged).toHaveBeenCalledWith(second.id);
  });

  it('changes nothing when cancelled', async () => {
    const user = userEvent.setup();
    mountAt('/app/', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.click(agencySelect());
    await user.click(await screen.findByRole('option', { name: 'Second PD' }));
    await user.click(
      within(await screen.findByRole('alertdialog', { name: 'Switch to Second PD?' })).getByRole('button', {
        name: 'Cancel',
      }),
    );
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(order).toEqual([]);
    expect(agencySelect()).toHaveTextContent('First PD');
  });

  it('says a refused switch changed nothing, and changes nothing: no cache cleared, no broadcast, no load', async () => {
    switchAnswer = () =>
      json(404, { code: 'not-found', status: 404, detail: 'No agency with that id exists in your account.' });
    const user = userEvent.setup();
    const { client } = mountAt('/app/', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.click(agencySelect());
    await user.click(await screen.findByRole('option', { name: 'Second PD' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Switch to Second PD?' });
    await user.click(within(dialog).getByRole('button', { name: 'Switch agency' }));

    expect(await within(dialog).findByText(/You cannot work in Second PD now, so nothing changed/)).toBeInTheDocument();
    expect(order).toEqual(['request']);
    expect(client.getQueryData<CurrentUser>(sessionQuery.queryKey)?.agencyId).toBe(first.id);
  });

  it('keeps the page when the switch could not be recorded (503 audit-unavailable)', async () => {
    switchAnswer = () =>
      json(503, {
        code: 'audit-unavailable',
        status: 503,
        title: 'Audit unavailable',
        detail: 'The access record could not be written, so the request was refused. Try again.',
      });
    const user = userEvent.setup();
    mountAt('/app/', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.click(agencySelect());
    await user.click(await screen.findByRole('option', { name: 'Second PD' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Switch to Second PD?' });
    await user.click(within(dialog).getByRole('button', { name: 'Switch agency' }));
    expect(await within(dialog).findByText(/could not be written/)).toBeInTheDocument();
    expect(order).toEqual(['request']);
  });

  it('is disabled, with the reason beside it, while this tab edits under a record lock', async () => {
    mountAt('/app/', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    act(() => {
      done = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    expect(agencySelect()).toBeDisabled();
    const reason = screen.getByText('Save or release the record you are editing to switch.');
    expect(agencySelect().getAttribute('aria-describedby')).toContain(reason.id);

    act(() => done());
    expect(agencySelect()).toBeEnabled();
    expect(screen.queryByText('Save or release the record you are editing to switch.')).toBeNull();
  });

  it('is disabled, with the reason beside it, while a form on the page holds typed input', async () => {
    mountAt('/app/', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    const typing = renderHook(({ unsaved }) => useReportUnsaved(unsaved), { initialProps: { unsaved: true } });
    expect(agencySelect()).toBeDisabled();
    expect(screen.getByText('Save or discard what you have typed to switch.')).toBeInTheDocument();

    typing.rerender({ unsaved: false });
    expect(agencySelect()).toBeEnabled();
  });

  it('is disabled, with the reason beside it, while a temporary password is on screen', async () => {
    mountAt('/app/', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    const shown = render(<TemporaryPassword password="Harbor-Lantern-Quiet-42" forName="Dana Reyes" />);
    expect(agencySelect()).toBeDisabled();
    const reason = screen.getByText(
      'This page shows something only once. Finish with it, or leave the page, to switch.',
    );
    expect(agencySelect().getAttribute('aria-describedby')).toContain(reason.id);

    shown.unmount();
    expect(agencySelect()).toBeEnabled();
  });
});

describe('the notice over an editor (D17)', () => {
  it('keeps the page hotkeys from acting behind it: no Release, no Save, no palette', async () => {
    editorActions.save.mockClear();
    editorActions.release.mockClear();
    const user = userEvent.setup();
    const { client } = mountAt('/app/editor', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Editor' });
    act(() => {
      done = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    act(() => followAgencyChange(client, second.id));
    const notice = await screen.findByRole('alertdialog', { name: /Your session is now working in/ });
    await waitFor(() => expect(within(notice).getByRole('button', { name: 'Switch back to First PD' })).toHaveFocus());

    await user.keyboard('{Escape}');
    await user.keyboard('{Alt>}s{/Alt}');
    await user.keyboard('{Control>}k{/Control}');
    expect(editorActions.release).not.toHaveBeenCalled();
    expect(editorActions.save).not.toHaveBeenCalled();
    expect(screen.queryByRole('dialog', { name: /Go to/ })).toBeNull();
    expect(screen.getByRole('alertdialog', { name: /Your session is now working in/ })).toBeInTheDocument();
  });
});

describe('a link that names its agency (D21)', () => {
  it('asks before switching, sends nothing without a click, and takes the parameter out of the address', async () => {
    const user = userEvent.setup();
    const { router, container } = mountAt(`/app/names?agency=${second.id}&tab=open`, userIn([first, second]));
    const dialog = await screen.findByRole('alertdialog', { name: 'Switch to Second PD?' });
    expect(dialog).toHaveTextContent('This link is for Second PD. You are working in First PD.');
    await waitFor(() => expect(router.history.location.href).toBe('/app/names?tab=open'));
    expect(order).toEqual([]);
    expect((await axe(container.ownerDocument.body)).violations).toEqual([]);

    await user.click(within(dialog).getByRole('button', { name: 'Switch agency' }));
    await waitFor(() => expect(order).toEqual(['request', 'clear', 'broadcast', 'load']));
    expect(switches).toEqual([{ agencyId: second.id }]);
    // Then the link's own address, without the parameter.
    expect(page.load).toHaveBeenCalledWith('/app/names?tab=open');
  });

  it('stays in the agency the session works in when the user says so', async () => {
    const user = userEvent.setup();
    mountAt(`/app/?agency=${second.id}`, userIn([first, second]));
    const dialog = await screen.findByRole('alertdialog', { name: 'Switch to Second PD?' });
    await user.click(within(dialog).getByRole('button', { name: 'Stay here' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(order).toEqual([]);
  });

  it.each([
    ['an agency that is not one of the user’s', elsewhere],
    ['the agency the session already works in', first.id],
    ['something that is no id', 'x'],
  ])('ignores %s without a word, and still takes it out of the address', async (_, value) => {
    const { router } = mountAt(`/app/names?agency=${value}`, userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Names' });
    await waitFor(() => expect(router.history.location.href).toBe('/app/names'));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(order).toEqual([]);
  });

  it('asks nothing over work in progress, and still takes the parameter out of the address', async () => {
    act(() => {
      done = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    const { router } = mountAt(`/app/names?agency=${second.id}`, userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Names' });
    await waitFor(() => expect(router.history.location.href).toBe('/app/names'));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(order).toEqual([]);
  });

  it('asks nothing of a user of one agency', async () => {
    const { router } = mountAt(`/app/?agency=${second.id}`, userIn([first]));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await waitFor(() => expect(router.history.location.href).toBe('/app/'));
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });
});

describe('the not-found page (D20)', () => {
  const sentence = /You are working in First PD\. If this record belongs to another of your agencies, switch agency/;

  it('tells a user of several agencies the record may be in another, every time', async () => {
    mountAt('/app/missing', userIn([first, second]));
    await screen.findByRole('heading', { level: 1, name: 'Page not found' });
    expect(screen.getByText(sentence)).toBeInTheDocument();
  });

  it('says nothing of agencies to a user of one', async () => {
    mountAt('/app/missing', userIn([first]));
    await screen.findByRole('heading', { level: 1, name: 'Page not found' });
    expect(screen.queryByText(sentence)).toBeNull();
  });
});
