// The search screen (roadmap 1.14, Screens, A6, A7) in a real router over its own route: its states, the groups and the
// single-kind view with its pager, an error that says the search did not complete, the term never in the URL, and a
// search sent only when the user asks for one (never on Back, focus, reconnect or a reload). The API is replaced.
import { QueryClient, QueryClientProvider, onlineManager, focusManager } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import type { SearchItem, SearchResult } from './api';

const root = vi.hoisted(() => ({ route: undefined as unknown }));
vi.mock('../../routes/base', async () => {
  const { createRootRoute: makeRoot } = await import('@tanstack/react-router');
  root.route = makeRoot();
  return { signedInRoute: root.route };
});

type Body = {
  term: string;
  kind?: string;
  page?: number;
  pageSize?: number;
  organizationType?: string;
  organizationTypeNotRecorded?: boolean;
};
type Answer = { data?: unknown; error?: unknown; status?: number };
const sent: Body[] = [];
let answer: (body: Body) => Answer | Promise<Answer> = () => ({ data: result([]) });
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: {
    POST: async (path: string, { body }: { body: Body }) => {
      expect(path).toBe('/api/v1/search');
      sent.push(body);
      const a = await answer(body);
      const status = a.status ?? 200;
      return { data: a.data, error: a.error, response: { ok: status < 400, status, url: path } };
    },
    // The organization types' labels (1.13), which the organizations' rows and type filter read.
    GET: async (path: string) => {
      expect(path).toBe('/api/v1/names/organization-types');
      return {
        data: [
          { code: 'Business', label: 'Business' },
          { code: 'School', label: 'School' },
        ],
        response: { ok: true, status: 200, url: path },
      };
    },
  },
}));

const { searchRoutes } = await import('./routes');

function item(kind: string, n: number, extra: Partial<SearchItem> = {}): SearchItem {
  return {
    kind,
    recordId: `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`,
    recordNumber: n,
    title: `${kind} ${n}`,
    details: [],
    date: null,
    status: null,
    matchedOn: 'Record number',
    soundsLike: false,
    ...extra,
  };
}

function result(
  groups: { kind: string; items: SearchItem[]; count?: number; countIsCapped?: boolean }[],
  searchedKinds = ['Person', 'Location', 'Incident'],
  page = 1,
): SearchResult {
  return {
    groups: groups.map((g) => ({ count: g.items.length, countIsCapped: false, ...g })),
    searchedKinds,
    pageNumber: page,
    pageSize: 50,
  };
}

const reader = { userId: 'u', roles: [], permissions: ['records.read'] } as unknown as CurrentUser;

function mount(entries: { pathname: string; state?: object }[] = [{ pathname: '/search' }]) {
  const tree = (root.route as ReturnType<typeof createRootRoute>).addChildren([...searchRoutes]);
  const history = createMemoryHistory({ initialEntries: entries.map((e) => e.pathname) });
  // The entries' states, as a palette or an earlier visit left them.
  entries.forEach((e, i) => {
    if (e.state && i === entries.length - 1) history.replace(e.pathname, { ...e.state });
  });
  const router = createRouter({ routeTree: tree, history, context: { user: reader } as never });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const app = () => (
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>
  );
  const view = render(app());
  // The page loaded again over the same history entry and the same cache.
  const reload = () => {
    view.unmount();
    render(app());
  };
  return { router, client, reload };
}

async function searchFor(text: string) {
  const user = userEvent.setup();
  const box = await screen.findByRole('searchbox', { name: 'Search for' });
  await user.clear(box);
  if (text) await user.type(box, text);
  await user.click(screen.getByRole('button', { name: 'Search' }));
  return user;
}

beforeEach(() => {
  sent.length = 0;
  answer = () => ({ data: result([]) });
});

describe('the search screen', () => {
  it('waits for a term, and sends nothing until the user asks', async () => {
    mount();
    expect(await screen.findByRole('heading', { level: 1, name: 'Search' })).toBeInTheDocument();
    expect(screen.getByText(/then press Search/)).toBeInTheDocument();
    await searchFor('');
    expect(screen.getByText('Enter something to search for.')).toBeInTheDocument();
    expect(sent).toEqual([]);
  });

  it('shows the groups in the server’s order with their counts, rows linking to each record', async () => {
    let release: () => void = () => undefined;
    answer = () =>
      new Promise((resolve) => {
        release = () =>
          resolve({
            data: result(
              [
                {
                  kind: 'Person',
                  items: [
                    item('Person', 10001, {
                      title: 'Venn, Marisol',
                      details: ['Born 4/17/1990', 'F'],
                      pseudonym: 'M.V.',
                      matchedOn: 'Name',
                    }),
                  ],
                  count: 10,
                  countIsCapped: true,
                },
                {
                  kind: 'Incident',
                  items: [item('Incident', 10002, { title: '26-004583', date: '2026-11-03', status: 'Open' })],
                },
                { kind: 'Vehicle', items: [item('Vehicle', 10003, { title: 'BXR4518 TX' })] },
              ],
              ['Person', 'Location', 'Vehicle', 'Incident', 'FieldContact'],
            ),
          });
      });
    const { router } = mount();
    await searchFor('venn');
    expect(await screen.findByText('Searching…', { selector: 'p:not([role])' })).toBeInTheDocument();
    expect(screen.getByRole('status', { name: '' })).toHaveTextContent('Searching…');
    act(() => release());

    const persons = await screen.findByRole('region', { name: 'Persons, more than 10' });
    const link = within(persons).getByRole('link', { name: 'Venn, Marisol' });
    expect(link).toHaveAttribute('href', `/app/names/${item('Person', 10001).recordId}`);
    expect(within(persons).getByText(/use M\.V\. on anything that leaves/)).toBeInTheDocument();
    expect(within(persons).getByText('#10001')).toBeInTheDocument();
    expect(within(persons).getByRole('button', { name: 'More persons' })).toBeInTheDocument();

    const incidents = screen.getByRole('region', { name: 'Incidents, 1' });
    expect(within(incidents).getByRole('link', { name: '26-004583' })).toHaveAttribute(
      'href',
      `/app/incidents/${item('Incident', 10002).recordId}`,
    );
    expect(within(incidents).getByText('Nov 3, 2026')).toBeInTheDocument();
    expect(within(incidents).queryByRole('button', { name: /More/ })).toBeNull();
    // Vehicles link to their screen (A9).
    expect(screen.getByRole('link', { name: 'BXR4518 TX' })).toHaveAttribute(
      'href',
      `/app/vehicles/${item('Vehicle', 10003).recordId}`,
    );
    expect(screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent)).toEqual([
      'Persons, more than 10',
      'Incidents, 1',
      'Vehicles, 1',
    ]);
    expect(screen.getByText('Nothing found in locations and field contacts.')).toBeInTheDocument();
    expect(screen.getByRole('status', { name: '' })).toHaveTextContent(
      'Found persons, more than 10; incidents, 1; vehicles, 1.',
    );
    expect(sent).toEqual([{ term: 'venn' }]);
    // The term is in the entry's state, and nowhere in the address.
    expect(router.state.location.href).toBe('/search');
    expect(router.state.location.state.typedSearch?.search).toEqual({ term: 'venn' });
  });

  it('shows a field contact by its number with its kind, reason, day and standing, linked to its screen', async () => {
    const contact = item('FieldContact', 70003, {
      title: '#70003',
      details: ['Consensual encounter', 'Suspicious person'],
      date: '2026-07-14',
      status: 'Awaiting review',
    });
    answer = () => ({ data: result([{ kind: 'FieldContact', items: [contact] }], ['Incident', 'FieldContact']) });
    mount();
    await searchFor('70003');
    const contacts = await screen.findByRole('region', { name: 'Field contacts, 1' });
    expect(within(contacts).getByRole('link', { name: '#70003' })).toHaveAttribute(
      'href',
      `/app/field-contacts/${contact.recordId}`,
    );
    for (const text of ['Consensual encounter', 'Suspicious person', 'Jul 14, 2026', 'Awaiting review'])
      expect(within(contacts).getByText(text)).toBeInTheDocument();
    // Its number is its title, so it is not said twice.
    expect(within(contacts).getAllByText('#70003')).toHaveLength(1);
  });

  it('says nothing matched and names the kinds searched', async () => {
    answer = () => ({ data: result([], ['Person', 'Organization', 'Incident']) });
    mount();
    await searchFor('zzyzx');
    expect(await screen.findByText('Nothing you can open matches.', { selector: 'p:not([role])' })).toBeVisible();
    expect(screen.getByText('Searched persons, organizations and incidents.')).toBeInTheDocument();
  });

  it('opens one kind with "More", paged in the URL, and goes back to every kind', async () => {
    answer = (body) =>
      body.kind
        ? {
            data: result(
              [
                {
                  kind: 'Person',
                  items: [item('Person', 20000 + (body.page ?? 1))],
                  count: 200,
                  countIsCapped: true,
                },
              ],
              ['Person'],
              body.page,
            ),
          }
        : { data: result([{ kind: 'Person', items: [item('Person', 1)], count: 10, countIsCapped: true }]) };
    const { router } = mount();
    const user = await searchFor('smith');
    await user.click(await screen.findByRole('button', { name: 'More persons' }));
    expect(await screen.findByRole('heading', { level: 2, name: 'Persons, more than 200' })).toBeInTheDocument();
    expect(router.state.location.search).toEqual({ kind: 'Person' });
    await user.click(screen.getByRole('button', { name: /next page/i }));
    expect(await screen.findByText('Person 20002')).toBeInTheDocument();
    expect(router.state.location.search).toEqual({ kind: 'Person', page: 2 });
    expect(router.state.location.href).not.toMatch(/smith/i);
    expect(sent).toEqual([
      { term: 'smith' },
      { term: 'smith', kind: 'Person', page: 1, pageSize: 50 },
      { term: 'smith', kind: 'Person', page: 2, pageSize: 50 },
    ]);
    await user.click(screen.getByRole('button', { name: 'All kinds' }));
    expect(await screen.findByRole('button', { name: 'More persons' })).toBeInTheDocument();
    expect(router.state.location.search).toEqual({});
    // Every kind's first rows were still in memory: shown from there, not searched (and audited) again.
    expect(sent).toHaveLength(3);
  });

  it('shows an organization’s type and closed date, and filters their own view by type, kept in the URL as a code', async () => {
    const arcade = item('Organization', 30, {
      title: 'Plano Video Arcade',
      matchedOn: 'Name',
      organizationType: 'Business',
      closedOn: '2025-08-31',
    });
    const lanes = item('Organization', 31, { title: 'Plano Lanes', matchedOn: 'Name' });
    const school = item('Organization', 32, {
      title: 'Plano Senior High',
      matchedOn: 'Name',
      organizationType: 'School',
    });
    answer = (body) =>
      body.kind
        ? {
            data: result(
              [
                {
                  kind: 'Organization',
                  items: body.organizationTypeNotRecorded
                    ? [lanes]
                    : body.organizationType
                      ? [school]
                      : [arcade, lanes, school],
                },
              ],
              ['Organization'],
            ),
          }
        : {
            data: result(
              [{ kind: 'Organization', items: [arcade, lanes], count: 12, countIsCapped: true }],
              ['Person', 'Organization'],
            ),
          };
    const { router } = mount();
    const user = await searchFor('plano');

    const organizations = await screen.findByRole('region', { name: 'Organizations, more than 12' });
    const rowOf = (name: string) => {
      const row = within(organizations).getByRole('link', { name }).closest('li');
      if (!row) throw new Error(`No row for ${name}`);
      return row;
    };
    const arcadeRow = rowOf('Plano Video Arcade');
    expect(arcadeRow).toHaveTextContent('Business');
    expect(within(arcadeRow).getByText('Closed on Aug 31, 2025')).toBeInTheDocument();
    expect(within(organizations).getByRole('link', { name: 'Plano Video Arcade' })).toHaveAttribute(
      'href',
      `/app/names/${arcade.recordId}`,
    );
    const lanesRow = rowOf('Plano Lanes');
    expect(within(lanesRow).getByText('Type not recorded')).toBeInTheDocument();
    expect(within(lanesRow).queryByText(/Closed on/)).toBeNull();
    // The filter is in the organizations' own view only.
    expect(screen.queryByRole('button', { name: /Organization type/ })).toBeNull();

    await user.click(within(organizations).getByRole('button', { name: 'More organizations' }));
    await user.click(await screen.findByRole('button', { name: /Organization type/ }));
    await user.click(screen.getByRole('option', { name: 'Type not recorded' }));
    expect(await screen.findByRole('region', { name: 'Organizations, 1' })).toHaveTextContent('Plano Lanes');
    expect(router.state.location.search).toEqual({ kind: 'Organization', org: 'none' });

    await user.click(screen.getByRole('button', { name: /Organization type/ }));
    await user.click(screen.getByRole('option', { name: 'School' }));
    expect(await screen.findByRole('link', { name: 'Plano Senior High' })).toBeInTheDocument();
    expect(router.state.location.search).toEqual({ kind: 'Organization', org: 'School' });
    expect(router.state.location.href).not.toMatch(/plano/i);
    expect(sent).toEqual([
      { term: 'plano' },
      { term: 'plano', kind: 'Organization', page: 1, pageSize: 50 },
      { term: 'plano', kind: 'Organization', page: 1, pageSize: 50, organizationTypeNotRecorded: true },
      { term: 'plano', kind: 'Organization', page: 1, pageSize: 50, organizationType: 'School' },
    ]);

    // Back to the type not recorded: still in memory, so shown without a search; and every kind drops the filter.
    act(() => router.history.back());
    expect(await screen.findByRole('link', { name: 'Plano Lanes' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'All kinds' }));
    expect(await screen.findByRole('region', { name: 'Organizations, more than 12' })).toBeInTheDocument();
    expect(router.state.location.search).toEqual({});
    expect(sent).toHaveLength(4);
  });

  it('reads the type filter from the URL only with the organizations’ kind', async () => {
    mount([
      { pathname: '/search?kind=Person&org=School', state: { typedSearch: { search: { term: 'plano', run: 1 } } } },
    ]);
    await waitFor(() => expect(sent).toEqual([{ term: 'plano', kind: 'Person', page: 1, pageSize: 50 }]));
    expect(screen.queryByRole('button', { name: /Organization type/ })).toBeNull();
  });

  it('shows a type typed into the address in another letter case as chosen', async () => {
    answer = () => ({ data: result([{ kind: 'Organization', items: [] }], ['Organization']) });
    mount([
      {
        pathname: '/search?kind=Organization&org=school',
        state: { typedSearch: { search: { term: 'plano', run: 1 } } },
      },
    ]);
    await waitFor(() =>
      expect(sent).toEqual([
        { term: 'plano', kind: 'Organization', page: 1, pageSize: 50, organizationType: 'school' },
      ]),
    );
    expect(await screen.findByRole('button', { name: /Organization type/ })).toHaveTextContent('School');
  });

  it('sends "All kinds" when its results are no longer in memory', async () => {
    answer = (body) => ({
      data: result([{ kind: 'Person', items: [item('Person', body.kind ? 2 : 1)], count: 10, countIsCapped: true }]),
    });
    mount([{ pathname: '/search?kind=Person', state: { typedSearch: { search: { term: 'smith', run: 1 } } } }]);
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'All kinds' }));
    expect(await screen.findByText('Person 1')).toBeInTheDocument();
    expect(sent).toEqual([{ term: 'smith', kind: 'Person', page: 1, pageSize: 50 }, { term: 'smith' }]);
  });

  it('sends "All kinds" again when its last sending failed, and never announces a failed search as found', async () => {
    let fail = false;
    answer = (body) =>
      fail && !body.kind
        ? { status: 503, error: { code: 'search-timeout', title: 'Search', detail: 'The search took too long.' } }
        : { data: result([{ kind: 'Person', items: [item('Person', 1)], count: 10, countIsCapped: true }]) };
    const { router } = mount();
    const user = await searchFor('smith');
    await user.click(await screen.findByRole('button', { name: 'More persons' }));
    await screen.findByRole('button', { name: 'All kinds' });
    act(() => router.history.back());
    await screen.findByRole('button', { name: 'More persons' });
    fail = true;
    await user.click(screen.getByRole('button', { name: 'Search' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The search did not complete');
    expect(screen.getByRole('status', { name: '' })).toHaveTextContent(/^$/);
    act(() => router.history.forward());
    fail = false;
    await user.click(await screen.findByRole('button', { name: 'All kinds' }));
    expect(await screen.findByRole('button', { name: 'More persons' })).toBeInTheDocument();
    expect(sent).toHaveLength(4);
  });

  it('sends the same search again when Search is pressed again, in the same history entry', async () => {
    let n = 0;
    answer = () => ({ data: result([{ kind: 'Incident', items: [item('Incident', ++n)] }]) });
    const { router } = mount();
    const user = await searchFor('26-004583');
    expect(await screen.findByText('Incident 1')).toBeInTheDocument();
    const entries = router.history.length;
    await user.click(screen.getByRole('button', { name: 'Search' }));
    expect(await screen.findByText('Incident 2')).toBeInTheDocument();
    expect(sent).toEqual([{ term: '26-004583' }, { term: '26-004583' }]);
    expect(router.history.length).toBe(entries);
  });

  it('does not send a search twice while one is on its way', async () => {
    let release: () => void = () => undefined;
    answer = () =>
      new Promise((resolve) => {
        release = () => resolve({ data: result([{ kind: 'Incident', items: [item('Incident', 9)] }]) });
      });
    mount();
    const user = await searchFor('26-004583');
    await user.click(screen.getByRole('button', { name: 'Search' }));
    act(() => release());
    expect(await screen.findByText('Incident 9')).toBeInTheDocument();
    expect(sent).toHaveLength(1);
  });

  it('shows the term’s own validation message on the field', async () => {
    answer = () => ({
      status: 400,
      error: {
        code: 'validation',
        title: 'Validation failed',
        errors: { Term: ['Enter at least 3 letters or digits.'] },
      },
    });
    mount();
    await searchFor('ab');
    expect(await screen.findByText('Enter at least 3 letters or digits.')).toBeInTheDocument();
    expect(screen.getByRole('searchbox', { name: 'Search for' })).toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it.each([
    ['search-timeout', 503, 'The search took too long. Add a word or search one kind.'],
    ['search-rebuilding', 503, 'The lists are being rebuilt. Try again shortly.'],
    ['search-busy', 429, 'You already have 2 searches running. Wait for one to finish, then search again.'],
  ])('says the search did not complete on %s, never "nothing found"', async (code, status, detail) => {
    answer = () => ({ status, error: { code, title: 'Search', detail } });
    mount();
    await searchFor('garcia');
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The search did not complete');
    expect(alert).toHaveTextContent(detail);
    expect(screen.queryByText(/Nothing you can open matches/)).toBeNull();
    // Not retried by itself.
    expect(sent).toHaveLength(1);
  });

  it('runs a search the palette asked for once, and never again on Back, focus or reconnect (A7)', async () => {
    answer = (body) => ({
      data: result(body.term === 'garcia' ? [] : [{ kind: 'Incident', items: [item('Incident', 7)] }]),
    });
    const { router } = mount([
      { pathname: '/search', state: { typedSearch: { search: { term: '26-004583', run: 1 } } } },
    ]);
    expect(await screen.findByRole('link', { name: 'Incident 7' })).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    // The request to run is taken off the entry.
    await waitFor(() => expect(router.state.location.state.typedSearch?.search).toEqual({ term: '26-004583' }));
    expect(screen.getByRole('searchbox', { name: 'Search for' })).toHaveValue('26-004583');

    act(() => {
      focusManager.setFocused(false);
      focusManager.setFocused(true);
      onlineManager.setOnline(false);
      onlineManager.setOnline(true);
    });
    act(() => focusManager.setFocused(undefined));

    await searchFor('garcia');
    expect(await screen.findByText('Nothing you can open matches.', { selector: 'p:not([role])' })).toBeVisible();
    expect(sent).toHaveLength(2);
    act(() => router.history.back());
    // Back shows the results still in memory, without a search.
    expect(await screen.findByRole('link', { name: 'Incident 7' })).toBeInTheDocument();
    expect(screen.getByRole('searchbox', { name: 'Search for' })).toHaveValue('26-004583');
    act(() => router.history.forward());
    expect(await screen.findByText('Nothing you can open matches.', { selector: 'p:not([role])' })).toBeVisible();
    expect(sent).toHaveLength(2);
  });

  it('asks the user to press Search when the results are gone, as after a change of agency', async () => {
    answer = () => ({ data: result([{ kind: 'Incident', items: [item('Incident', 7)] }]) });
    const { client, reload } = mount();
    await searchFor('26-004583');
    expect(await screen.findByRole('link', { name: 'Incident 7' })).toBeInTheDocument();
    // What a change of agency or user does (auth/activeAgency.ts): every query's results go, and the page starts again.
    act(() => client.clear());
    reload();
    expect(await screen.findByText('Press Search to run it again.')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Incident 7' })).toBeNull();
    expect(screen.getByRole('searchbox', { name: 'Search for' })).toHaveValue('26-004583');
    expect(sent).toHaveLength(1);
  });

  it('never searches on arriving at an entry that holds a term but no request to run (a reload)', async () => {
    mount([{ pathname: '/search', state: { typedSearch: { search: { term: 'venn' } } } }]);
    expect(await screen.findByText('Press Search to run it again.')).toBeInTheDocument();
    expect(sent).toEqual([]);
  });

  it('says that field contacts are found by number only, to those it searched them for', async () => {
    answer = () => ({ data: result([], ['Person', 'FieldContact']) });
    mount();
    await searchFor('venn');
    expect(await screen.findByRole('link', { name: 'Find one by person, plate or place' })).toHaveAttribute(
      'href',
      '/app/field-contacts/search',
    );
    answer = () => ({ data: result([]) });
    await searchFor('vennn');
    await waitFor(() => expect(screen.queryByText(/found here by their number only/)).toBeNull());
  });
});
