// What opens Recent and its panel (roadmap 5.1) over a server that answers as the API does: beside the page, over its edge and as
// a phone's sheet; the focus; opening, removing and clearing; and the record's page that puts itself on the list.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { agencySettingsQuery } from '../../api/agency';
import { sessionQuery, type CurrentUser } from '../../auth/session';
import { AppFrame } from '../../layout/AppFrame';
import { latestRecentQuery, recentFreshMs, recentPanelQuery, type RecentRecord } from './api';
import { NoteOpened } from './NoteOpened';
import { RecentButton, RecentSkipLink } from './RecentButton';
import { RecentlyOpened } from './RecentlyOpened';
import { RecentPanel } from './RecentPanel';
import { RecentProvider } from './RecentProvider';

const minutesAgo = (n: number) => new Date(Date.now() - n * 60_000).toISOString();
const none = { detail: null, nameType: null, fullName: null, dateOfBirth: null, status: null };
const report: RecentRecord = {
  ...none,
  recordType: 'Incident',
  recordId: 'i1',
  recordNumber: 10001,
  identifier: '26-004613',
  status: 'Draft',
  pinned: false,
  lastAtUtc: minutesAgo(0),
};
const person: RecentRecord = {
  ...none,
  recordType: 'Name',
  recordId: 'n1',
  recordNumber: 10002,
  identifier: 'Carter, Marcus',
  detail: 'born 03/12/1994',
  nameType: 'Person',
  pinned: false,
  lastAtUtc: minutesAgo(1),
};
const place: RecentRecord = {
  ...none,
  recordType: 'Location',
  recordId: 'l1',
  recordNumber: 10003,
  identifier: '2300 E 14th St',
  pinned: true,
  lastAtUtc: null,
};

/** What the server holds, and every request but the antiforgery token's. */
let items: RecentRecord[] = [];
let pinned: RecentRecord[] = [];
let refusePins = false;
let failing: string | undefined;
/** What a read waits for before it answers, with what the list held when it was asked. */
let slowGet: Promise<unknown> | undefined;
let refuseSettings = false;

/** Holds back the reads asked from now on; what it returns lets them go. */
function holdReads(): () => void {
  let release = () => {};
  slowGet = new Promise<void>((resolve) => (release = resolve));
  return () => release();
}
let requests: string[] = [];

/** A window this many rem wide. */
function windowOf(rem: number) {
  let now = rem;
  const changed = new Set<() => void>();
  vi.stubGlobal('matchMedia', (query: string) => {
    const [, side, width] = /\((min|max)-width: ([\d.]+)rem\)/.exec(query) ?? [];
    return {
      get matches() {
        return side === 'min' ? now >= Number(width) : side === 'max' ? now <= Number(width) : false;
      },
      media: query,
      addEventListener: (_: string, listener: () => void) => changed.add(listener),
      removeEventListener: (_: string, listener: () => void) => changed.delete(listener),
    };
  });
  /** Makes the open window that wide. */
  return (width: number) => {
    now = width;
    changed.forEach((listener) => listener());
  };
}

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });

beforeEach(() => {
  items = [report, person];
  pinned = [place];
  refusePins = false;
  failing = undefined;
  slowGet = undefined;
  refuseSettings = false;
  requests = [];
  windowOf(85);
  vi.stubGlobal('fetch', async (input: RequestInfo | URL) => {
    const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
    const { pathname, search } = new URL(request.url);
    const path = pathname.replace('/api/v1', '');
    if (path === '/auth/antiforgery') return json(200, { headerName: 'X-T', requestToken: 't' });
    requests.push(`${request.method} ${path}${search}`);
    if (failing === request.method) return json(500, { title: 'The server could not do it.', status: 500 });
    if (path === '/agency/settings') {
      await slowGet;
      return json(refuseSettings ? 500 : 200, {});
    }
    if (path.startsWith('/me/pins/'))
      return refusePins ? json(404, { title: 'Not found', status: 404 }) : json(200, { pinned: false });
    if (request.method === 'GET') {
      const take = Number(new URLSearchParams(search).get('take') ?? 99);
      const listed = items.slice(0, take);
      await slowGet;
      return json(200, {
        items: listed,
        pinnedItems: search.includes('pinned=true') ? pinned : [],
        keptDays: 30,
      });
    }
    if (request.method === 'DELETE')
      items = path === '/me/recent' ? [] : items.filter((i) => !path.endsWith(i.recordId));
    return new Response(null, { status: 204 });
  });
});
afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

function mount(at = '/', home = <h1>Home</h1>, userId = 'u1') {
  const root = createRootRoute({
    component: () => (
      <RecentProvider userId={userId} hasPanel takesPeople>
        <AppFrame
          nav={null}
          header={<RecentButton />}
          banner={<button type="button">Dismiss the notice</button>}
          side={<RecentPanel />}
          sideSkipLink={<RecentSkipLink />}
        >
          <Outlet />
        </AppFrame>
      </RecentProvider>
    ),
  });
  const page = (path: string, element: React.ReactNode) =>
    createRoute({ getParentRoute: () => root, path, component: () => element });
  const router = createRouter({
    routeTree: root.addChildren([
      page('/', home),
      page(
        '/names/$id',
        <>
          <h1>Carter, Marcus</h1>
          <NoteOpened recordType="Name" recordId="n1" />
          <label>
            Alias <input />
          </label>
        </>,
      ),
      page('/incidents/$id', <h1>The report</h1>),
    ]),
    basepath: '/app',
    history: createMemoryHistory({ initialEntries: [`/app${at}`] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(sessionQuery.queryKey, { userId: 'u', permissions: ['records.read'] } as unknown as CurrentUser);
  client.setQueryDefaults(sessionQuery.queryKey, { staleTime: Infinity });
  client.setQueryDefaults(agencySettingsQuery.queryKey, { staleTime: Infinity });
  client.setQueryData(agencySettingsQuery.queryKey, {
    timeZoneId: 'America/Chicago',
    timeDisplayFormat: '24h',
  } as never);
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return { router, client, ...view };
}

const recentButton = () => screen.findByRole('button', { name: 'Recent' });
const rows = () => screen.getAllByRole('link').filter((l) => l.dataset.recentLink !== undefined);

describe('at a desk', () => {
  it('opens beside the page with the pinned records first, says whose list it is, and passes axe', async () => {
    const user = userEvent.setup();
    const { container } = mount();
    const button = await recentButton();
    expect(button).toHaveAttribute('aria-expanded', 'false');
    expect(requests).toEqual([]);
    await user.click(button);

    const panel = await screen.findByRole('complementary', { name: 'Recent' });
    expect(panel).toHaveFocus();
    // The panel is where its tab was.
    expect(screen.queryByRole('button', { name: 'Recent' })).toBeNull();
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(requests).toEqual(['GET /me/recent?pinned=true']);
    expect(rows().map((r) => r.getAttribute('href'))).toEqual([
      '/app/locations/l1',
      '/app/incidents/i1',
      '/app/names/n1',
    ]);
    expect(within(panel).getAllByRole('heading', { level: 3 })[0]).toHaveTextContent('Pinned');
    expect(panel).toHaveTextContent('Person · born 03/12/1994');
    expect(panel).toHaveTextContent('Only you see this list. Kept 30 days. A record you may no longer see drops off.');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('stays open when a record is opened, and shuts from its own button', async () => {
    const user = userEvent.setup();
    const { router } = mount();
    await user.click(await recentButton());
    await user.click(await screen.findByRole('link', { name: /Incident 26-004613/ }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/i1'));
    expect(screen.getByRole('complementary', { name: 'Recent' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Close Recent' }));
    expect(screen.queryByRole('complementary', { name: 'Recent' })).toBeNull();
    expect(await recentButton()).toHaveFocus();
  });

  it('asks again on the way to another page when what it shows is a minute old, so a record out of reach goes', async () => {
    const user = userEvent.setup();
    const { router, client } = mount();
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(3));
    items = [report];
    await act(() => router.navigate({ to: '/incidents/i1' }));
    await screen.findByRole('heading', { name: 'The report' });
    expect(requests).toEqual(['GET /me/recent?pinned=true']);

    const { queryKey } = recentPanelQuery;
    act(() => void client.setQueryData(queryKey, (data) => data, { updatedAt: Date.now() - recentFreshMs - 1 }));
    await act(() => router.navigate({ to: '/' }));
    await waitFor(() => expect(rows()).toHaveLength(2));
    expect(screen.queryByText('Carter, Marcus')).toBeNull();
    expect(requests).toEqual(['GET /me/recent?pinned=true', 'GET /me/recent?pinned=true']);
  });

  it('moves through the records with the arrow keys, and Escape gives the focus back to the button', async () => {
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(3));
    // From the panel itself the arrows do nothing; from a record they move, and stop at the ends.
    rows()[0]?.focus();
    await user.keyboard('{ArrowUp}');
    expect(rows()[0]).toHaveFocus();
    await user.keyboard('{ArrowDown}{ArrowDown}{ArrowDown}');
    expect(rows()[2]).toHaveFocus();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('complementary', { name: 'Recent' })).toBeNull();
    expect(await recentButton()).toHaveFocus();
  });

  it('shows the kinds the filter asks for, and says so when there are none', async () => {
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(3));
    await user.click(screen.getByRole('radio', { name: 'People' }));
    expect(rows().map((r) => r.textContent)).toEqual([expect.stringContaining('Carter, Marcus')]);
    await user.click(screen.getByRole('radio', { name: 'Vehicles' }));
    expect(screen.getByText(/None of these lately/)).toBeInTheDocument();
    expect(requests).toHaveLength(1);
  });

  it('takes one record off, which a pinned one is not offered, and keeps the focus in the panel', async () => {
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(screen.queryByRole('button', { name: /Take 2300 E 14th St/ })).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Take Carter, Marcus off the list' }));
    await waitFor(() => expect(requests).toContain('DELETE /me/recent/Name/n1'));
    expect(rows()).toHaveLength(2);
    expect(screen.getByRole('complementary', { name: 'Recent' })).toHaveFocus();
  });

  it('shows the button that takes a record off to a mouse on the row, and not to a finger, which presses the row', async () => {
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    const name = await screen.findByText('Carter, Marcus');
    const button = screen.getByRole('button', { name: 'Take Carter, Marcus off the list' });
    const row = button.closest('li > div');

    await user.pointer({ keys: '[TouchA>]', target: name });
    expect(row).not.toHaveAttribute('data-pointed-at');
    await user.pointer({ keys: '[/TouchA]', target: name });

    await user.hover(name);
    expect(row).toHaveAttribute('data-pointed-at', 'true');
    await user.unhover(name);
    expect(row).not.toHaveAttribute('data-pointed-at');
  });

  it('takes it out of what Ctrl K remembers too, and a cleared list whole', async () => {
    const user = userEvent.setup();
    const { client } = mount();
    const remembered = latestRecentQuery(9).queryKey;
    const list = { items: [report, person], pinnedItems: [], keptDays: 30 };
    client.setQueryData(remembered, list);
    await user.click(await recentButton());
    await user.click(await screen.findByRole('button', { name: 'Take Carter, Marcus off the list' }));
    await waitFor(() => expect(client.getQueryData(remembered)).toBeUndefined());

    client.setQueryData(remembered, list);
    await user.click(screen.getByRole('button', { name: 'Clear list' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Clear list' }));
    await waitFor(() => expect(client.getQueryData(remembered)).toBeUndefined());
  });

  it('lets no answer that set out earlier bring a cleared list back', async () => {
    const user = userEvent.setup();
    const { client } = mount();
    await user.click(await recentButton());
    await user.click(await screen.findByRole('button', { name: 'Clear list' }));
    const dialog = await screen.findByRole('alertdialog');
    const early = holdReads();
    void client.invalidateQueries({ queryKey: ['me', 'recent', 'panel'] });
    await waitFor(() => expect(requests.filter((r) => r.startsWith('GET /me/recent'))).toHaveLength(2));
    slowGet = undefined;
    await user.click(within(dialog).getByRole('button', { name: 'Clear list' }));
    // Asked again after the clearing, and the answer from before it is nobody's.
    await waitFor(() => expect(requests.filter((r) => r.startsWith('GET /me/recent'))).toHaveLength(3));
    await act(async () => early());
    await waitFor(() => expect(client.isFetching()).toBe(0));
    expect(rows()).toHaveLength(1);
  });

  it('puts a record back when the server could not take it off', async () => {
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(3));
    failing = 'DELETE';
    await user.click(screen.getByRole('button', { name: 'Take Carter, Marcus off the list' }));
    expect(await screen.findByText('Could not take the record off your list')).toBeInTheDocument();
    await waitFor(() => expect(rows()).toHaveLength(3));
  });

  it('clears the list after asking, and leaves the pinned records', async () => {
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    await user.click(await screen.findByRole('button', { name: 'Clear list' }));
    const dialog = await screen.findByRole('alertdialog');
    expect(dialog).toHaveTextContent('your pinned records stay as they are');
    expect(requests.some((r) => r.startsWith('DELETE'))).toBe(false);
    await user.click(within(dialog).getByRole('button', { name: 'Clear list' }));
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(requests).toContain('DELETE /me/recent');
    expect(screen.queryByRole('button', { name: 'Clear list' })).toBeNull();
    // Nor does a pinned record say when it was last opened.
    expect(rows()[0]).toHaveTextContent(/^2300 E 14th St.*Place$/);
  });

  it('says what will fill an empty list, and what went wrong when it cannot be read', async () => {
    items = [];
    pinned = [];
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    expect(await screen.findByText('Nothing here yet. A record shows up as soon as you open it.')).toBeInTheDocument();
  });

  it('says that it is loading, and what went wrong when only the agency settings cannot be read', async () => {
    const answer = holdReads();
    const user = userEvent.setup();
    const { client } = mount();
    client.removeQueries({ queryKey: agencySettingsQuery.queryKey });
    refuseSettings = true;
    await user.click(await recentButton());
    expect(await screen.findByText('Loading your recent records…')).toBeInTheDocument();
    await act(async () => answer());
    expect(await screen.findByText('Could not load your recent records')).toBeInTheDocument();
    expect(screen.queryByText('Loading your recent records…')).toBeNull();
  });

  it('says what went wrong when the list cannot be read', async () => {
    failing = 'GET';
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    expect(await screen.findByText('Could not load your recent records')).toBeInTheDocument();
    expect(screen.queryByText(/Nothing here yet/)).toBeNull();
  });
});

describe('on a screen where the lists keep their tables beside it', () => {
  const panel = () => screen.queryByRole('complementary', { name: 'Recent' });

  it('stands open from the start and takes nothing from the page', async () => {
    windowOf(105);
    mount();
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(panel()).toBeInTheDocument();
    expect(document.body).toHaveFocus();
  });

  it('stays shut once the user shut it, for them alone, until they open it again', async () => {
    windowOf(105);
    const user = userEvent.setup();
    const first = mount();
    await user.click(await screen.findByRole('button', { name: 'Close Recent' }));
    first.unmount();
    const second = mount();
    const tab = await recentButton();
    expect(panel()).toBeNull();
    second.unmount();
    const other = mount('/', undefined, 'u2');
    expect(await screen.findByRole('complementary', { name: 'Recent' })).toBeInTheDocument();
    other.unmount();

    expect(tab).not.toBeInTheDocument();
    const third = mount();
    await user.click(await recentButton());
    third.unmount();
    // Also in a window where it does not start open by itself.
    windowOf(96);
    mount();
    expect(await screen.findByRole('complementary', { name: 'Recent' })).toBeInTheDocument();
  });

  it('is reached from the top of the page by a skip link, which opens a shut one', async () => {
    windowOf(105);
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('link', { name: 'Skip to Recent' }));
    expect(panel()).toHaveFocus();
    await user.keyboard('{Escape}');
    expect(panel()).toBeNull();
    await user.click(screen.getByRole('link', { name: 'Skip to Recent' }));
    expect(panel()).toHaveFocus();
  });

  it('gives the focus to its tab when the window gets too narrow for it, and takes none from the page', async () => {
    const resize = windowOf(105);
    const user = userEvent.setup();
    mount();
    await waitFor(() => expect(rows()).toHaveLength(3));
    act(() => rows()[1]?.focus());
    act(() => resize(64));
    expect(panel()).toBeNull();
    const tab = await recentButton();
    await waitFor(() => expect(tab).toHaveFocus());

    // The same from the question it asks, which goes with it.
    act(() => resize(105));
    await user.click(await screen.findByRole('button', { name: 'Clear list' }));
    expect(screen.getByRole('alertdialog')).toContainElement(document.activeElement as HTMLElement);
    act(() => resize(64));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    await waitFor(async () => expect(await recentButton()).toHaveFocus());

    act(() => resize(105));
    await user.click(screen.getByRole('button', { name: 'Dismiss the notice' }));
    act(() => resize(64));
    await new Promise(requestAnimationFrame);
    expect(screen.getByRole('button', { name: 'Dismiss the notice' })).toHaveFocus();
  });

  it('follows another tab without taking the focus, also when it was opened by hand here', async () => {
    windowOf(96);
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    expect(panel()).toHaveFocus();
    await user.click(screen.getByRole('button', { name: 'Dismiss the notice' }));
    const elsewhere = (choice: string) =>
      act(() => {
        window.localStorage.setItem('ar.recent.u1', choice);
        window.dispatchEvent(new StorageEvent('storage'));
      });
    elsewhere('shut');
    expect(panel()).toBeNull();
    elsewhere('open');
    expect(panel()).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Dismiss the notice' })).toHaveFocus();
  });

  it('leaves the latest few off the home page, which are the first in it', async () => {
    windowOf(105);
    const user = userEvent.setup();
    mount('/', <RecentlyOpened />);
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(screen.queryByRole('heading', { name: 'Recently opened' })).toBeNull();
    expect(requests).toEqual(['GET /me/recent?pinned=true']);
    await user.click(screen.getByRole('button', { name: 'Close Recent' }));
    expect(await screen.findByRole('heading', { name: 'Recently opened' })).toBeInTheDocument();
  });
});

describe('where the page has no room beside it', () => {
  it('does not open by itself, whatever was chosen in a wider window', async () => {
    window.localStorage.setItem('ar.recent.u1', 'open');
    windowOf(64);
    const user = userEvent.setup();
    const { unmount } = mount();
    await user.click(await recentButton());
    expect(await screen.findByRole('complementary', { name: 'Recent' })).toHaveFocus();
    await user.keyboard('{Escape}');
    expect(await recentButton()).toHaveFocus();
    unmount();
    expect(window.localStorage.getItem('ar.recent.u1')).toBe('open');
  });

  it('lies over the page, and shuts when the user goes on in the page', async () => {
    windowOf(64);
    const user = userEvent.setup();
    mount('/names/n1');
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(3));
    expect(screen.getByRole('complementary', { name: 'Recent' })).toBeInTheDocument();
    await user.click(screen.getByRole('textbox', { name: 'Alias' }));
    expect(screen.queryByRole('complementary', { name: 'Recent' })).toBeNull();
    expect(screen.getByRole('textbox', { name: 'Alias' })).toHaveFocus();
  });

  it('shuts when the user goes to a banner above the page, which it covers too', async () => {
    windowOf(64);
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(3));
    act(() => screen.getByRole('button', { name: 'Dismiss the notice' }).focus());
    expect(screen.queryByRole('complementary', { name: 'Recent' })).toBeNull();
  });
});

describe('on a phone', () => {
  it('is a dialog from the right edge, which shuts when a record is opened', async () => {
    windowOf(24);
    const user = userEvent.setup();
    const { router, baseElement } = mount();
    await user.click(await recentButton());
    const sheet = await screen.findByRole('dialog', { name: 'Recent' });
    await waitFor(() => expect(within(sheet).getAllByRole('link')).toHaveLength(3));
    expect((await axe(baseElement)).violations).toEqual([]);
    await user.click(within(sheet).getByRole('link', { name: /Incident 26-004613/ }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/i1'));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('shuts when the user goes Back, which changes the page behind it', async () => {
    windowOf(24);
    const user = userEvent.setup();
    const { router } = mount();
    await act(() => router.navigate({ to: '/incidents/i1' }));
    await user.click(await recentButton());
    await screen.findByRole('dialog', { name: 'Recent' });
    act(() => router.history.back());
    await waitFor(() => expect(router.state.location.pathname).toBe('/'));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('gives the focus back to the button when it is closed', async () => {
    windowOf(24);
    const user = userEvent.setup();
    mount();
    await user.click(await recentButton());
    await user.click(await screen.findByRole('button', { name: 'Close Recent' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await waitFor(async () => expect(await recentButton()).toHaveFocus());
  });
});

describe("a record's page", () => {
  it('puts the record on the list once, and at the top of an open panel without asking for the list again', async () => {
    const user = userEvent.setup();
    const { router } = mount();
    await user.click(await recentButton());
    await user.click(await screen.findByRole('link', { name: /Carter, Marcus/ }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/names/n1'));
    await waitFor(() => expect(rows()[1]).toHaveTextContent('Carter, Marcus'));
    expect(requests).toEqual(['GET /me/recent?pinned=true', 'GET /me/pins/Name/n1', 'PUT /me/recent/Name/n1']);
  });

  it('asks for the list again when the record is new to it', async () => {
    items = [report];
    const user = userEvent.setup();
    const { router } = mount();
    await user.click(await recentButton());
    await waitFor(() => expect(rows()).toHaveLength(2));
    items = [person, report];
    await router.navigate({ to: '/names/n1' });
    await waitFor(() => expect(rows()).toHaveLength(3));
  });

  it('sends nothing for a record the server will not show', async () => {
    refusePins = true;
    mount('/names/n1');
    await screen.findByRole('heading', { name: 'Carter, Marcus' });
    await waitFor(() => expect(requests).toEqual(['GET /me/pins/Name/n1']));
    await new Promise((done) => setTimeout(done, 0));
    expect(requests).toHaveLength(1);
  });

  it('says nothing when the note fails', async () => {
    failing = 'PUT';
    mount('/names/n1');
    await waitFor(() => expect(requests).toContain('PUT /me/recent/Name/n1'));
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('the latest few for a home page', () => {
  it('are five at most, with the way to the whole list', async () => {
    items = Array.from({ length: 7 }, (_, i) => ({ ...report, recordId: `i${i}`, identifier: `26-00000${i}` }));
    const user = userEvent.setup();
    const { container } = mount('/', <RecentlyOpened />);
    await waitFor(() => expect(rows()).toHaveLength(5));
    expect(requests).toEqual(['GET /me/recent?take=5']);
    expect((await axe(container)).violations).toEqual([]);
    await user.click(screen.getByRole('button', { name: 'See all' }));
    expect(await screen.findByRole('complementary', { name: 'Recent' })).toHaveFocus();
  });

  it('take no room on the home page when nothing has been opened', async () => {
    items = [];
    const { container } = mount('/', <RecentlyOpened />);
    // Shown once the list is read, and then not at all: the Recent panel is where the list lives.
    await waitFor(() => expect(requests.some((r) => r.includes('recent'))).toBe(true));
    await screen.findByRole('button', { name: /Recent/ });
    expect(screen.queryByRole('heading', { name: 'Recently opened' })).toBeNull();
    expect(container.querySelector('section')).toBeNull();
  });
});
