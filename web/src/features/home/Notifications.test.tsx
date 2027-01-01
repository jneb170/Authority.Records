// The notifications on home (roadmap 4.4) over a server that answers as the API does: clearing one or all, opening one, the ones
// beyond the first few; what the box says when it is empty or refused.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  RouterProvider,
} from '@tanstack/react-router';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { agencySettingsQuery } from '../../api/agency';
import { Notifications } from './Notifications';
import type { Notice } from './noticesApi';

const minutesAgo = (n: number) => new Date(Date.now() - n * 60_000).toISOString();
const notice = (n: number, more: Partial<Notice> = {}): Notice => ({
  id: `n${n}`,
  kind: 'Returned',
  recordType: 'Incident',
  recordId: `i${n}`,
  recordNumber: 10000 + n,
  identifier: `26-00000${n}`,
  byName: 'Sam Sergeant',
  dueOn: null,
  happenedAtUtc: minutesAgo(n),
  ...more,
});

/** What the server holds, what it is asked, and what it refuses. */
let notices: Notice[] = [];
let requests: string[] = [];
let failing: string | undefined;
/** Holds the answers to the requests that start with it until the test lets them go. */
let held: { start: string; until: Promise<void> } | undefined;

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });

beforeEach(() => {
  notices = [];
  requests = [];
  failing = undefined;
  held = undefined;
  vi.stubGlobal('fetch', async (input: RequestInfo | URL) => {
    const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
    const { pathname, searchParams } = new URL(request.url);
    const path = pathname.replace('/api/v1/me', '');
    if (pathname.endsWith('/auth/antiforgery')) return json(200, { headerName: 'X-T', requestToken: 't' });
    requests.push(`${request.method} ${path}`);
    const refused = failing;
    if (held && `${request.method} ${path}${searchParams.has('take') ? '?take' : ''}` === held.start) await held.until;
    if (refused && `${request.method} ${path}`.startsWith(refused))
      return json(422, { title: 'Refused', status: 422, detail: 'The server said no.', code: 'refused' });
    const id = path.split('/')[2];
    if (request.method === 'GET') {
      const take = Number(searchParams.get('take') ?? 99);
      return json(200, { items: notices.slice(0, take), totalCount: notices.length, keptDays: 30 });
    }
    const upTo = searchParams.get('upTo') ?? '';
    notices = notices.filter((n) => (id && n.id !== id) || n.happenedAtUtc > upTo);
    return new Response(null, { status: 204 });
  });
});
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

function mount() {
  const root = createRootRoute();
  const page = (path: string, element: React.ReactNode) =>
    createRoute({ getParentRoute: () => root, path, component: () => element });
  const router = createRouter({
    routeTree: root.addChildren([
      page(
        '/',
        <main>
          <h1>Home</h1>
          <Notifications />
        </main>,
      ),
      page('/incidents/$id', <h1>The report</h1>),
    ]),
    basepath: '/app',
    history: createMemoryHistory({ initialEntries: ['/app/'] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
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
  return { user: userEvent.setup(), router, client, ...view };
}

const box = (name: string) => screen.findByRole('region', { name });
const asked = (start: string) => requests.filter((r) => r.startsWith(start));

describe('notifications', () => {
  it('lists the latest four, each a link to its record, says how many there are, and passes axe', async () => {
    notices = [1, 2, 3, 4, 5, 6].map((n) => notice(n));
    const { container, user } = mount();
    const list = await box('Notifications');
    const links = await within(list).findAllByRole('link');
    expect(links.map((l) => l.getAttribute('href'))).toEqual([1, 2, 3, 4].map((n) => `/app/incidents/i${n}`));
    expect(links[0]).toHaveAccessibleName(/^Report 26-000001 was returned to you by Sam Sergeant \d\d:\d\d C[SD]T$/);
    expect(list).toHaveTextContent(/Notifications6/);
    expect(within(list).getAllByRole('listitem')[0]).toHaveTextContent(/\d\d:\d\d C[SD]T/);
    expect((await axe(container)).violations).toEqual([]);

    await user.click(within(list).getByRole('button', { name: 'Show all 6' }));
    await waitFor(() => expect(within(list).getAllByRole('link')).toHaveLength(6));
    await user.click(within(list).getByRole('button', { name: 'Show fewer' }));
    await waitFor(() => expect(within(list).getAllByRole('link')).toHaveLength(4));
  });

  it('is one line when there is nothing', async () => {
    mount();
    expect(await box('Notifications')).toHaveTextContent(/^NotificationsNothing new\.$/);
    expect(screen.queryByRole('button', { name: /Clear/ })).not.toBeInTheDocument();
  });

  it('clears one with one press, goes on to the next, and shows one more in its place', async () => {
    notices = [1, 2, 3, 4, 5].map((n) => notice(n));
    const { user } = mount();
    const list = await box('Notifications');
    await user.click(await within(list).findByRole('button', { name: /^Clear: Report 26-000002 / }));
    expect(within(list).getByRole('button', { name: /^Clear: Report 26-000003 / })).toHaveFocus();
    await waitFor(() =>
      expect(
        within(list)
          .getAllByRole('link')
          .map((l) => l.getAttribute('href')),
      ).toEqual([1, 3, 4, 5].map((n) => `/app/incidents/i${n}`)),
    );
    expect(notices.map((n) => n.id)).toEqual(['n1', 'n3', 'n4', 'n5']);
    // None is held back any more, so the next is cleared without asking for the list.
    const reads = asked('GET /notices').length;
    await user.keyboard('{Enter}');
    await waitFor(() => expect(notices).toHaveLength(3));
    expect(within(list).getAllByRole('link')).toHaveLength(3);
    expect(asked('GET /notices')).toHaveLength(reads);
  });

  it('clears one that is opened', async () => {
    notices = [notice(1), notice(2)];
    const { user, router } = mount();
    await user.click(await screen.findByRole('link', { name: /26-000001/ }));
    expect(await screen.findByRole('heading', { name: 'The report' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/incidents/i1');
    await waitFor(() => expect(notices.map((n) => n.id)).toEqual(['n2']));
  });

  it('clears all it has seen, and keeps what came since', async () => {
    notices = [notice(2), notice(3)];
    const { user } = mount();
    const list = await box('Notifications');
    await within(list).findAllByRole('link');
    notices = [notice(1), ...notices];
    await user.click(within(list).getByRole('button', { name: 'Clear all' }));
    await waitFor(() => expect(within(list).getAllByRole('link')).toHaveLength(1));
    expect(within(list).getByRole('link')).toHaveAccessibleName(/26-000001/);
    expect(within(list).getByRole('heading')).toHaveFocus();
  });

  it('puts one back that the server did not clear, and says so', async () => {
    notices = [notice(1), notice(2)];
    failing = 'DELETE';
    const { user } = mount();
    const list = await box('Notifications');
    await user.click(await within(list).findByRole('button', { name: /^Clear: Report 26-000001 / }));
    expect(await within(list).findByText('The server said no.')).toBeInTheDocument();
    await waitFor(() => expect(within(list).getAllByRole('link')).toHaveLength(2));
  });
});

describe('notifications, slow or refused', () => {
  /** Lets the held answers go. */
  const hold = (start: string) => {
    let release: () => void = () => {};
    held = { start, until: new Promise<void>((resolve) => (release = resolve)) };
    return () => release();
  };

  it('keeps the few as they read while all are asked for, and when they are refused', async () => {
    // New year in UTC, still 31 December 2026 in the agency's zone: a day of the agency's year is shown without it.
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2027-01-01T00:30:00Z') });
    notices = [notice(1, { kind: 'TaskAssigned', recordType: 'Case', dueOn: '2026-12-31' })];
    notices.push(...[2, 3, 4, 5, 6].map((n) => notice(n)));
    const { user } = mount();
    const list = await box('Notifications');
    const read = () =>
      within(list)
        .getAllByRole('listitem')
        .map((row) => row.textContent);
    const before = read();
    expect(before[0]).toMatch(/due Dec 31 \d\d:\d\d C[SD]T$/);

    const release = hold('GET /notices');
    failing = 'GET /notices';
    await user.click(within(list).getByRole('button', { name: 'Show all 6' }));
    await waitFor(() => expect(asked('GET /notices')).toHaveLength(2));
    expect(read()).toEqual(before);
    release();
    expect(await within(list).findByText('The server said no.')).toBeInTheDocument();
    expect(read()).toEqual(before);

    failing = undefined;
    await user.click(within(list).getByRole('button', { name: 'Show all 6' }));
    await waitFor(() => expect(read()).toHaveLength(6));
    expect(within(list).queryByText('The server said no.')).not.toBeInTheDocument();
  });

  it('keeps the keyboard on "Clear all" while it is answered and when it is refused', async () => {
    notices = [notice(1), notice(2)];
    const { user } = mount();
    const list = await box('Notifications');
    const release = hold('DELETE /notices');
    failing = 'DELETE';
    const button = within(list).getByRole('button', { name: /^Clear all/ });
    await user.click(button);
    await waitFor(() => expect(asked('DELETE')).toHaveLength(1));
    // A button that is switched off drops the keyboard; this one only takes no second press.
    expect(button).toBeEnabled();
    await user.click(button);
    release();
    expect(await within(list).findByText('The server said no.')).toBeInTheDocument();
    expect(button).toHaveFocus();
    expect(asked('DELETE')).toHaveLength(1);
    expect(within(list).getAllByRole('link')).toHaveLength(2);
  });

  it('says one was refused though the next went through, and puts it back', async () => {
    notices = [1, 2, 3].map((n) => notice(n));
    const { user } = mount();
    const list = await box('Notifications');
    const release = hold('DELETE /notices/n2');
    failing = 'DELETE /notices/n1';
    const [first, second] = ['1', '2'].map((n) =>
      within(list).getByRole('button', { name: new RegExp(`^Clear: Report 26-00000${n} `) }),
    );
    act(() => {
      first?.click();
      second?.click();
    });
    expect(await within(list).findByText('The server said no.')).toBeInTheDocument();
    release();
    await waitFor(() => expect(within(list).getAllByRole('link')).toHaveLength(2));
    expect(within(list).getAllByRole('link')[0]).toHaveAccessibleName(/26-000001/);
    expect(within(list).getByText('The server said no.')).toBeInTheDocument();
    expect(list).toHaveTextContent(/^Notifications2/);

    // What is pressed next is a new try: the old refusal goes with it.
    failing = undefined;
    await user.click(within(list).getByRole('button', { name: 'Clear all' }));
    expect(await within(list).findByText('Nothing new.')).toBeInTheDocument();
    expect(within(list).queryByText('The server said no.')).not.toBeInTheDocument();
  });
});
