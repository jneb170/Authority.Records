// The name search mounted with its URL parameters and its typed search (the history entry's state) as props: the
// router, the session, the settings and the API are replaced, so this checks what the screen does with what it is
// given and what it asks the router for.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { organizationFilter, type NameListParams } from './api';
import { nameListSearch, readNameTyped, withDefaults, type NameListSearch, type NameTypedSearch } from './listSearch';

/** The URL's search and the typed search together, as the route gives them to the screen. */
type All = NameListSearch & NameTypedSearch;

const navigate = vi.fn();
let settingsState: { data: unknown; error: unknown } = {
  data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', lockTimeoutSeconds: 600, hotkeys: {} },
  error: null,
};
const listCalls: unknown[] = [];
/** The driver's licence searches made: each one's whole search. */
const licenceCalls: unknown[] = [];
/** The names the licence search answers with. */
let licenceItems: unknown[] = [];
/** How many names the licence search says it found, when more than the page it answers with. */
let licenceTotal: number | undefined;
/** The names the list answers with (none by default). */
let listItems: unknown[] = [];
/** The warrant marker requests: the name ids each asked about. */
const markerCalls: string[][] = [];
/** When set, the marker request fails with it. */
let markerFailure: unknown;

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/names">{children}</a>,
  useNavigate: () => navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => settingsState }));
let permissions = ['name.read'];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  nameListQuery: (params: NameListParams, from?: string, to?: string) => ({
    queryKey: ['names', 'list', params, from, to],
    queryFn: () => {
      listCalls.push({ params, from, to });
      return Promise.resolve({ items: listItems, pageNumber: 1, pageSize: 50, totalCount: listItems.length });
    },
  }),
  nameLicenceQuery: (search: { page: number; size: number }) => ({
    queryKey: ['names', 'licence', search],
    queryFn: () => {
      licenceCalls.push(search);
      return Promise.resolve({
        items: licenceItems,
        pageNumber: search.page,
        pageSize: search.size,
        totalCount: licenceTotal ?? licenceItems.length,
      });
    },
  }),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () => Promise.resolve(type === 'State' ? [{ id: 'tx', label: 'Texas' }] : []),
  }),
  organizationTypesQuery: {
    queryKey: ['organization-types'],
    queryFn: () =>
      Promise.resolve([
        { code: 'Business', label: 'Business' },
        { code: 'FinancialInstitution', label: 'Financial institution' },
      ]),
  },
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve(Object.fromEntries(ids.map((id) => [id, 'D. Reyes']))),
    enabled: ids.length > 0,
  }),
}));

vi.mock('../warrants/api', async (original) => ({
  ...(await original<typeof import('../warrants/api')>()),
  warrantMarkersQuery: (ids: readonly string[]) => ({
    queryKey: ['warrants', 'markers', ids],
    queryFn: () => {
      markerCalls.push([...ids]);
      if (markerFailure) return Promise.reject(markerFailure);
      return Promise.resolve([{ nameId: 'n2', activeCount: 1, restricted: false }]);
    },
  }),
}));

const { NameListScreen } = await import('./NameListScreen');

function show(search: All) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = (s: All) => (
    <QueryClientProvider client={client}>
      <NameListScreen params={withDefaults(s)} search={nameListSearch.parse(s)} typed={readNameTyped(s)} />
    </QueryClientProvider>
  );
  const result = render(ui(search));
  return { ...result, show: (s: All) => result.rerender(ui(s)) };
}

type Call = {
  search: (p: NameListSearch) => NameListSearch;
  state: (p: object) => { typedSearch?: Record<string, NameTypedSearch | undefined> };
};
const lastCall = () => navigate.mock.calls.at(-1)?.[0] as Call;

/** What the screen's last navigate call would make of the current search: its URL and its typed search together. */
function lastSearch(prev: All = {}): All {
  const call = lastCall();
  const typed = call.state({ typedSearch: { names: readNameTyped(prev) } }).typedSearch?.names ?? {};
  return { ...call.search(nameListSearch.parse(prev)), ...typed };
}

/** The URL part alone of the last navigate call. */
const lastUrl = (prev: All = {}) => lastCall().search(nameListSearch.parse(prev));

beforeEach(() => {
  navigate.mockReset();
  listCalls.length = 0;
  licenceCalls.length = 0;
  licenceItems = [];
  licenceTotal = undefined;
  markerCalls.length = 0;
  markerFailure = undefined;
  listItems = [];
  settingsState = {
    data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', lockTimeoutSeconds: 600, hotkeys: {} },
    error: null,
  };
});

describe('NameListScreen', () => {
  beforeEach(() => {
    permissions = ['name.read'];
  });

  it('offers no export for an identifier typed as a name, which the list does not search', () => {
    permissions = ['name.read', 'records.export'];
    show({ q: '123-45-6789' } as All);
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
  });

  it('offers the CSV export only with records.export and name.read', () => {
    const { unmount } = show({});
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
    unmount();
    permissions = ['records.export'];
    const second = show({});
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
    second.unmount();
    permissions = ['name.read', 'records.export'];
    show({});
    expect(screen.getByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
  });

  it('leads with the search and shows the newest names before one is made', async () => {
    const { container } = show({});
    expect(screen.getByRole('searchbox', { name: /Part of a name/ })).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: 'Recently added' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('keeps the search box, its focus and an open Refine when its own search changes the address', async () => {
    const view = show({});
    const box = screen.getByRole('searchbox', { name: /Part of a name/ });
    await userEvent.click(screen.getByRole('button', { name: 'Refine' }));
    await userEvent.type(box, 'Carter{Enter}');
    expect(lastSearch()).toMatchObject({ q: 'Carter', page: 1 });
    // The name is kept in the history entry's state, never in the URL.
    expect(lastUrl()).not.toHaveProperty('q');
    // The router answers with the new address: the same form stays, focused, with Refine open.
    view.show({ q: 'Carter', page: 1 });
    expect(screen.getByRole('searchbox', { name: /Part of a name/ })).toBe(box);
    expect(box).toHaveFocus();
    expect(screen.getByRole('group', { name: 'Refine by what you know' })).toBeVisible();
  });

  it('shows the filters of a search restored from outside the form (Back, a link)', () => {
    const view = show({ q: 'Carter' });
    view.show({ q: 'Nguyen' });
    expect(screen.getByRole('searchbox', { name: /Part of a name/ })).toHaveValue('Nguyen');
  });

  it("shows the first address's filters again after a search and Back to it", async () => {
    const view = show({});
    await userEvent.type(screen.getByRole('searchbox', { name: /Part of a name/ }), 'Carter{Enter}');
    view.show({ q: 'Carter', page: 1 });
    view.show({});
    expect(screen.getByRole('searchbox', { name: /Part of a name/ })).toHaveValue('');
  });

  it('refuses an identifier typed as a name, and a value it cannot search, on their fields', async () => {
    show({});
    await userEvent.type(screen.getByRole('searchbox', { name: /Part of a name/ }), '123-45-6789');
    await userEvent.click(screen.getByRole('button', { name: 'Refine' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Age from' }), '150');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(navigate).not.toHaveBeenCalled();
    expect(screen.getByRole('searchbox', { name: /Part of a name/ })).toHaveAccessibleDescription(
      /looks like an SSN or a license number/,
    );
    expect(screen.getByRole('textbox', { name: 'Age from' })).toHaveAccessibleDescription(/0 to 120/);
  });

  it('searches a height range typed as 510 or 6-2, in inches', async () => {
    show({});
    await userEvent.click(screen.getByRole('button', { name: 'Refine' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Height from' }), '510');
    await userEvent.type(screen.getByRole('textbox', { name: 'Height to' }), '6-2');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(lastSearch()).toMatchObject({ heightMin: 70, heightMax: 74 });
    // The heights went to the history entry's state, never the address.
    expect(lastUrl()).not.toHaveProperty('heightMin');
  });

  it('shows a restored height range as feet and inches', () => {
    show({ heightMin: 70 });
    expect(screen.getByRole('textbox', { name: 'Height from' })).toHaveValue('5\'10"');
  });

  it('refuses a height it cannot read, on its field, and does not search', async () => {
    show({});
    await userEvent.click(screen.getByRole('button', { name: 'Refine' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Height to' }), '5.10');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(navigate).not.toHaveBeenCalled();
    expect(screen.getByRole('textbox', { name: 'Height to' })).toHaveAccessibleDescription(/Type a height such as 510/);
  });

  it('refuses a name of more than six words, as the server does', async () => {
    show({});
    await userEvent.type(screen.getByRole('searchbox', { name: /Part of a name/ }), 'Ana, Maria de la Garza y Lopez');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(navigate).not.toHaveBeenCalled();
    expect(screen.getByRole('searchbox', { name: /Part of a name/ })).toHaveAccessibleDescription(/at most 6 words/);
  });

  it('asks the on-screen keyboard for digits on the age, weight and height fields', async () => {
    show({});
    await userEvent.click(screen.getByRole('button', { name: 'Refine' }));
    for (const name of ['Age from', 'Age to', 'Weight from (lb)', 'Height to']) {
      expect(screen.getByRole('textbox', { name })).toHaveAttribute('inputmode', 'numeric');
    }
  });

  it('does not search an identifier that a history entry still holds, and says so', async () => {
    show({ q: '123-45-6789' });
    expect(screen.getByText('Not searched')).toBeInTheDocument();
    expect(screen.queryByRole('grid')).toBeNull();
    await new Promise((r) => setTimeout(r, 0));
    expect(listCalls).toEqual([]);
  });

  it('Clear sends every filter as empty', async () => {
    show({ q: 'Carter', sex: '11111111-1111-4111-8111-111111111111', ageMin: 18 });
    await userEvent.click(screen.getByRole('button', { name: 'Clear' }));
    const next = lastSearch({ q: 'Carter', sex: '11111111-1111-4111-8111-111111111111', ageMin: 18 });
    expect(next.q).toBeUndefined();
    expect(next.sex).toBeUndefined();
    expect(next.ageMin).toBeUndefined();
    // The age and the name went to the history entry's state, the sex to the URL.
    expect(lastUrl()).not.toHaveProperty('ageMin');
  });

  it('marks a row whose person has an active warrant, in words beside the name, for a reader of warrants', async () => {
    const name = (id: string, last: string) => ({
      id,
      lastOrBusinessName: last,
      firstName: 'Ray',
      middleName: null,
      nameType: 'Person',
      dateOfBirth: null,
      recordNumber: 7,
      isLocked: false,
      lockedByUserId: null,
      primaryMugshotUrl: null,
    });
    listItems = [name('n1', 'Doe'), name('n2', 'Roe')];
    permissions = ['name.read', 'warrant.read'];
    const { container } = show({});
    // The row header carries the marker, so the row's name says it too.
    expect(await screen.findByRole('rowheader', { name: 'Roe Active warrant' })).toBeInTheDocument();
    expect(screen.getByRole('rowheader', { name: 'Doe' })).toBeInTheDocument();
    expect(markerCalls).toEqual([['n1', 'n2']]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says the names were not checked for warrants when the markers cannot be read, never leaving rows to read as none', async () => {
    listItems = [{ id: 'n1', lastOrBusinessName: 'Doe', nameType: 'Person', recordNumber: 7, isLocked: false }];
    permissions = ['name.read', 'warrant.read'];
    markerFailure = new Error('offline');
    show({});
    expect(await screen.findByText('Warrants not checked')).toBeInTheDocument();
    expect(screen.getByText(/These names could not be checked for warrants/)).toBeInTheDocument();
  });

  it('asks nothing about warrants of a user who may not read them', async () => {
    listItems = [{ id: 'n1', lastOrBusinessName: 'Doe', nameType: 'Person', recordNumber: 7, isLocked: false }];
    show({});
    expect(await screen.findByRole('rowheader', { name: 'Doe' })).toBeInTheDocument();
    expect(markerCalls).toEqual([]);
  });

  it('turns an age into dates in the agency zone, and waits for the settings to do it', async () => {
    settingsState = { data: undefined, error: new Error('down') };
    show({ ageMin: 18 });
    expect(await screen.findByText(/A search by age needs your agency’s settings/)).toBeInTheDocument();
    expect(listCalls).toEqual([]);
  });

  it('searches by driver’s license in a body of its own, never the address or the history entry', async () => {
    const user = userEvent.setup();
    permissions = ['name.read', 'records.export'];
    licenceItems = [
      { id: 'n1', recordNumber: 10001, nameType: 'Person', lastOrBusinessName: 'Garza', isLocked: false },
    ];
    show({ q: 'Garza' });
    expect(screen.getByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
    const toggle = screen.getByRole('button', { name: 'Search by driver’s license' });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await user.click(toggle);
    const form = screen.getByRole('search', { name: 'Search names by driver’s license' });
    await user.type(within(form).getByRole('textbox', { name: /Driver’s license number/ }), ' tx1234567 ');
    await user.click(within(form).getByRole('button', { name: 'Search' }));

    expect(await screen.findByRole('heading', { name: 'Driver’s license results' })).toBeInTheDocument();
    expect(await screen.findByText('Garza')).toBeInTheDocument();
    expect(screen.getByText(/searched by driver’s license only/)).toBeInTheDocument();
    // Trimmed and in capitals, as stored; any state.
    expect(licenceCalls).toEqual([
      { seq: 1, number: 'TX1234567', stateId: undefined, sort: 'num', desc: true, page: 1, size: 50 },
    ]);
    // The form stays open while its results show, so Clear is at hand.
    expect(toggle).toBeDisabled();
    // The router was never asked to put it anywhere.
    expect(navigate).not.toHaveBeenCalled();
    // The export would export the name search, which is not what is shown: not offered meanwhile.
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();

    await user.click(within(form).getByRole('button', { name: 'Clear' }));
    expect(await screen.findByRole('heading', { name: 'Results' })).toBeInTheDocument();
    const number = within(form).getByRole('textbox', { name: /Driver’s license number/ });
    expect(number).toHaveValue('');
    // The Clear button went with what it cleared: the number field has the focus.
    expect(number).toHaveFocus();
  });

  it('asks for the number before a license search, and narrows by the state chosen', async () => {
    const user = userEvent.setup();
    show({});
    await user.click(screen.getByRole('button', { name: 'Search by driver’s license' }));
    const form = screen.getByRole('search', { name: 'Search names by driver’s license' });
    await user.click(within(form).getByRole('button', { name: 'Search' }));
    expect(within(form).getByText('Enter the license number.')).toBeInTheDocument();
    expect(licenceCalls).toEqual([]);

    await user.type(within(form).getByRole('textbox', { name: /Driver’s license number/ }), 'A1');
    await user.click(within(form).getByRole('button', { name: /License state/ }));
    await user.click(await screen.findByRole('option', { name: 'Texas' }));
    await user.click(within(form).getByRole('button', { name: 'Search' }));
    expect(await screen.findByText('No name has that driver’s license in that state.')).toBeInTheDocument();
    expect(licenceCalls).toEqual([{ seq: 1, number: 'A1', stateId: 'tx', sort: 'num', desc: true, page: 1, size: 50 }]);
  });

  it('sorts and pages the license results in memory, never the address', async () => {
    const user = userEvent.setup();
    licenceItems = [
      { id: 'n1', recordNumber: 10001, nameType: 'Person', lastOrBusinessName: 'Garza', isLocked: false },
    ];
    licenceTotal = 120;
    show({ q: 'Garza' });
    await user.click(screen.getByRole('button', { name: 'Search by driver’s license' }));
    const form = screen.getByRole('search', { name: 'Search names by driver’s license' });
    await user.type(within(form).getByRole('textbox', { name: /Driver’s license number/ }), 'A1');
    await user.click(within(form).getByRole('button', { name: 'Search' }));
    await screen.findByText('Garza');

    await user.click(screen.getByRole('button', { name: 'Next page' }));
    await screen.findByRole('columnheader', { name: /First/ });
    await user.click(screen.getByRole('columnheader', { name: /First/ }));
    await vi.waitFor(() => expect(licenceCalls).toHaveLength(3));
    expect(licenceCalls).toEqual([
      { seq: 1, number: 'A1', stateId: undefined, sort: 'num', desc: true, page: 1, size: 50 },
      { seq: 1, number: 'A1', stateId: undefined, sort: 'num', desc: true, page: 2, size: 50 },
      expect.objectContaining({ seq: 1, number: 'A1', sort: 'firstname', page: 1 }),
    ]);
    expect(navigate).not.toHaveBeenCalled();
    expect(screen.getByRole('heading', { name: 'Driver’s license results' })).toBeInTheDocument();
  });

  it('puts the name search back once the name search changes', async () => {
    const user = userEvent.setup();
    const { show: again } = show({});
    await user.click(screen.getByRole('button', { name: 'Search by driver’s license' }));
    const form = screen.getByRole('search', { name: 'Search names by driver’s license' });
    await user.type(within(form).getByRole('textbox', { name: /Driver’s license number/ }), 'A1');
    await user.click(within(form).getByRole('button', { name: 'Search' }));
    expect(await screen.findByRole('heading', { name: 'Driver’s license results' })).toBeInTheDocument();
    // Back, or a link, to another search.
    again({ q: 'Smith' });
    expect(await screen.findByRole('heading', { name: 'Results' })).toBeInTheDocument();
  });
});

describe('organizations in the list (roadmap 1.13 PR 5a)', () => {
  beforeEach(() => {
    permissions = ['name.read', 'name.write'];
  });
  const org = (over: object) => ({
    id: 'o1',
    recordNumber: 10100,
    nameType: 'Business',
    lastOrBusinessName: 'Lone Star Credit Union',
    organizationType: null,
    suggestedOrganizationType: 'FinancialInstitution',
    closedOn: null,
    isLocked: false,
    ...over,
  });

  it('is titled Organizations, drops the person columns and offers Classify to a writer', async () => {
    listItems = [org({ organizationType: 'Business', closedOn: '2025-08-31', suggestedOrganizationType: null })];
    show({ type: 'Business' });
    expect(screen.getByRole('heading', { level: 1, name: 'Organizations' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Classify organizations/ })).toBeInTheDocument();
    const table = await screen.findByRole('grid', { name: /Recently added names|Names found/ });
    expect(within(table).queryByRole('columnheader', { name: /Date of birth/ })).toBeNull();
    expect(within(table).queryByRole('columnheader', { name: /Suggested type/ })).toBeNull();
    expect(await within(table).findByText('Business', { selector: 'span' })).toBeInTheDocument();
    expect(within(table).getByText('Closed on 08/31/2025')).toBeInTheDocument();
  });

  it('filters by an organization type or "type not recorded", only with organizations', async () => {
    show({});
    await userEvent.click(screen.getByRole('button', { name: 'Refine' }));
    expect(screen.queryByRole('button', { name: /Organization type/ })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /People and organizations/ }));
    await userEvent.click(screen.getByRole('option', { name: 'Organization' }));
    await userEvent.click(screen.getByRole('button', { name: /Organization type/ }));
    await userEvent.click(screen.getByRole('option', { name: 'Type not recorded' }));
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(lastUrl()).toMatchObject({ type: 'Business', org: 'none' });
  });

  it('shows the suggestion beside each organization whose type is not recorded', async () => {
    listItems = [
      org({}),
      org({ id: 'o2', recordNumber: 10101, lastOrBusinessName: 'Acme', suggestedOrganizationType: null }),
    ];
    show({ type: 'Business', org: 'none' });
    const table = await screen.findByRole('grid');
    expect(within(table).getByRole('columnheader', { name: /Suggested type/ })).toBeInTheDocument();
    expect(await within(table).findByText('Financial institution')).toBeInTheDocument();
    expect(within(table).getByText('No suggestion')).toBeInTheDocument();
    expect(within(table).getAllByText('Type not recorded')).toHaveLength(2);
  });

  it('shows the organization type column only on the list of organizations, so the list of everyone fits', async () => {
    listItems = [org({})];
    show({ q: 'Lone Star' });
    const table = await screen.findByRole('grid');
    expect(within(table).queryByRole('columnheader', { name: /Organization type/ })).toBeNull();
  });

  it('reads the filter from the address as a short word, and sends it only with organizations', () => {
    expect(nameListSearch.parse({ org: 'Bad code!' }).org).toBeUndefined();
    expect(organizationFilter({ type: 'Person', org: 'none' })).toEqual({});
    expect(organizationFilter({ type: 'Business', org: 'none' })).toEqual({ organizationTypeNotRecorded: true });
    expect(organizationFilter({ type: 'Business', org: 'School' })).toEqual({ organizationType: 'School' });
  });
});
