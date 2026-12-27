// The two lists at the top of home (roadmap 4.4) over a server that answers as the API does: clearing one or all, opening one, the
// ones beyond the first few; adding, ticking off and taking the tick back; what each says when it is empty, refused or not offered.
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
import { unsavedChanges } from '../../components/useUnsavedGuard';
import { HomeLists } from './HomeLists';
import type { Notice } from './noticesApi';
import type { ToDo } from './toDosApi';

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
const toDo = (n: number, text = `To-do ${n}`): ToDo => ({ id: `t${n}`, text, createdAtUtc: minutesAgo(n) });

/** What the server holds, what it is asked, and what it refuses. */
let notices: Notice[] = [];
let toDos: ToDo[] = [];
let offered = true;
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
  toDos = [];
  offered = true;
  requests = [];
  failing = undefined;
  held = undefined;
  let added = 0;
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
    if (path.startsWith('/notices')) {
      if (request.method === 'GET') {
        const take = Number(searchParams.get('take') ?? 99);
        return json(200, { items: notices.slice(0, take), totalCount: notices.length, keptDays: 30 });
      }
      const upTo = searchParams.get('upTo') ?? '';
      notices = notices.filter((n) => (id && n.id !== id) || n.happenedAtUtc > upTo);
      return new Response(null, { status: 204 });
    }
    if (request.method === 'GET') return json(200, { items: toDos, offered, keptDays: 90 });
    const body = (await request.json()) as { text: string; done: boolean };
    if (request.method === 'POST') {
      const item: ToDo = { id: `added${++added}`, text: body.text, createdAtUtc: new Date().toISOString() };
      toDos = [item, ...toDos];
      return json(200, item);
    }
    const item = [...toDos, ...ticked].find((t) => t.id === id);
    if (!item) return json(404, { title: 'Not found', status: 404, code: 'not-found' });
    toDos = toDos.filter((t) => t !== item);
    ticked = ticked.filter((t) => t !== item);
    if (body.done) ticked.push(item);
    else toDos = [item, ...toDos];
    return new Response(null, { status: 204 });
  });
  ticked = [];
});
let ticked: ToDo[] = [];
afterEach(() => vi.unstubAllGlobals());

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
          <HomeLists />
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
    toDos = [toDo(1)];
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
    notices = [notice(1, { kind: 'TaskAssigned', recordType: 'Case', dueOn: `${new Date().getFullYear()}-12-31` })];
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

describe('to-dos', () => {
  const boxes = (list: HTMLElement) => within(list).queryAllByRole('checkbox');

  it('says whose they are, adds a line with Enter at the top, and passes axe', async () => {
    toDos = [toDo(1, 'Return the loaner radio')];
    const { container, user } = mount();
    const list = await box('To-dos');
    expect(list).toHaveTextContent('Only you see these. Not part of any record.');
    const field = within(list).getByRole('textbox', { name: 'Add a to-do' });
    expect(within(list).getByRole('button', { name: 'Add' })).toBeDisabled();
    await user.type(field, '  Call the lab back {Enter}');
    await waitFor(() => expect(boxes(list)).toHaveLength(2));
    expect(boxes(list)[0]).toHaveAccessibleName('Call the lab back');
    expect(field).toHaveValue('');
    expect(field).toHaveFocus();
    expect(toDos.map((t) => t.text)).toEqual(['Call the lab back', 'Return the loaner radio']);
    expect((await axe(container)).violations).toEqual([]);

    await user.type(field, '   {Enter}');
    expect(asked('POST')).toHaveLength(1);
  });

  it('adds a line with its button, and the keyboard goes on in the field', async () => {
    const { user } = mount();
    const list = await box('To-dos');
    const field = within(list).getByRole('textbox');
    await user.type(field, 'Call the lab back');
    await user.tab();
    expect(within(list).getByRole('button', { name: 'Add' })).toHaveFocus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(boxes(list)).toHaveLength(1));
    expect(field).toHaveValue('');
    expect(field).toHaveFocus();
  });

  it('counts as editing while a line is typed and not added', async () => {
    const { user } = mount();
    const field = within(await box('To-dos')).getByRole('textbox');
    await user.type(field, '  ');
    expect(unsavedChanges.any()).toBe(false);
    await user.type(field, 'Call');
    expect(unsavedChanges.any()).toBe(true);
    await user.type(field, '{Enter}');
    await waitFor(() => expect(unsavedChanges.any()).toBe(false));
  });

  it('ticks a line off with one press and takes it back with another, and counts the open ones', async () => {
    toDos = [toDo(1), toDo(2)];
    const { user, client } = mount();
    const list = await box('To-dos');
    const first = within(list).getByRole('checkbox', { name: 'To-do 1' });
    await user.click(first);
    expect(first).toBeChecked();
    expect(list).toHaveTextContent(/^To-dos1/);
    await waitFor(() => expect(toDos.map((t) => t.id)).toEqual(['t2']));
    // Still there, in its place, until the page is left.
    expect(boxes(list).map((b) => b.getAttribute('aria-label') ?? b.closest('label')?.textContent)).toEqual([
      'To-do 1',
      'To-do 2',
    ]);

    // The very same box, with the keyboard on it: a line that goes and comes back loses the reader's place.
    await user.keyboard(' ');
    expect(first).not.toBeChecked();
    expect(first).toHaveFocus();
    await waitFor(() => expect(toDos).toHaveLength(2));
    await waitFor(() => expect(client.isMutating()).toBe(0));
    expect(first).toBeInTheDocument();
    expect(first).toHaveFocus();
    expect(boxes(list)).toHaveLength(2);
    expect(list).toHaveTextContent(/^To-dos2/);

    // Once more, for the list the page holds now is the one with the line put back.
    await user.keyboard(' ');
    await waitFor(() => expect(toDos.map((t) => t.id)).toEqual(['t2']));
    expect(first).toBeChecked();
    expect(list).toHaveTextContent(/^To-dos1/);
  });

  it('keeps a line ticked off whose tick the server did not take back, and says why', async () => {
    toDos = [toDo(1)];
    const { user } = mount();
    const list = await box('To-dos');
    const only = within(list).getByRole('checkbox', { name: 'To-do 1' });
    await user.click(only);
    await waitFor(() => expect(toDos).toEqual([]));
    failing = 'PUT';
    await user.click(only);
    expect(await within(list).findByText('The server said no.')).toBeInTheDocument();
    expect(only).toBeInTheDocument();
    expect(only).toBeChecked();
  });

  it('says that one line was refused though the next line went through', async () => {
    toDos = [toDo(1), toDo(2)];
    const { user } = mount();
    const list = await box('To-dos');
    const [first, second] = boxes(list) as [HTMLElement, HTMLElement];
    let release: () => void = () => {};
    held = { start: 'PUT /to-dos/t1', until: new Promise<void>((resolve) => (release = resolve)) };
    failing = 'PUT /to-dos/t1';
    await user.click(first);
    await user.click(second);
    release();
    expect(await within(list).findByText('The server said no.')).toBeInTheDocument();
    await waitFor(() => expect(toDos.map((t) => t.id)).toEqual(['t1']));
    expect(first).not.toBeChecked();
    expect(second).toBeChecked();
    expect(within(list).getByText('The server said no.')).toBeInTheDocument();

    // What is pressed next is a new try.
    failing = undefined;
    await user.click(first);
    await waitFor(() => expect(toDos).toEqual([]));
    expect(within(list).queryByText('The server said no.')).not.toBeInTheDocument();
  });

  it('keeps the box small: five, and the rest on asking', async () => {
    toDos = [1, 2, 3, 4, 5, 6, 7].map((n) => toDo(n));
    const { user } = mount();
    const list = await box('To-dos');
    expect(boxes(list)).toHaveLength(5);
    await user.click(within(list).getByRole('button', { name: 'Show all 7' }));
    expect(boxes(list)).toHaveLength(7);
  });

  it('says why a line was not taken, keeps what was typed, and puts back a tick that failed', async () => {
    toDos = [toDo(1)];
    const { user } = mount();
    const list = await box('To-dos');
    failing = 'POST';
    const field = within(list).getByRole('textbox');
    await user.type(field, 'One more{Enter}');
    expect(await within(list).findByText('The server said no.')).toBeInTheDocument();
    expect(field).toHaveValue('One more');
    failing = 'PUT';
    await user.click(within(list).getByRole('checkbox'));
    await waitFor(() => expect(within(list).getAllByText('The server said no.')).toHaveLength(2));
    expect(within(list).getByRole('checkbox')).not.toBeChecked();
  });

  it('shows the list with the line that was added where it could not be read before', async () => {
    toDos = [toDo(1)];
    failing = 'GET /to-dos';
    const { user } = mount();
    const list = await box('To-dos');
    expect(within(list).getByText('The server said no.')).toBeInTheDocument();
    failing = undefined;
    await user.type(within(list).getByRole('textbox'), 'One more{Enter}');
    await waitFor(() => expect(boxes(list)).toHaveLength(2));
    expect(within(list).queryByText('The server said no.')).not.toBeInTheDocument();
  });

  it('is not there where the agency keeps no lists', async () => {
    offered = false;
    mount();
    await box('Notifications');
    await waitFor(() => expect(asked('GET /to-dos')).toHaveLength(1));
    expect(screen.queryByRole('region', { name: 'To-dos' })).not.toBeInTheDocument();
  });
});
