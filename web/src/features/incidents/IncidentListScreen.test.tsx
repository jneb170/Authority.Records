// The incident list mounted with its URL parameters as props: the router, the session, the settings and the API are
// replaced, so this checks what the screen does with what it is given (as NameListScreen.test.tsx does).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { mySettingsQuery } from '../../api/mySettings';
import { mySettingsOf } from '../../test/mySettings';
import type { IncidentListParams } from './api';

const navigate = vi.fn();
const searches = new WeakMap<Element, (prev: object) => object>();
/** The search a link navigates with from an address, as the address holds it. */
const searchOf = (link: Element, from: object) => JSON.parse(JSON.stringify(searches.get(link)?.(from))) as object;

vi.mock('@tanstack/react-router', () => ({
  // The search the link would navigate with, built from an empty current search, is kept for the tests to read.
  Link: ({ children, search }: { children: ReactNode; search?: (prev: object) => object }) => (
    <a
      href="/app/incidents"
      data-search={search ? JSON.stringify(search({})) : undefined}
      ref={(a) => void (a && search && searches.set(a, search))}
    >
      {children}
    </a>
  ),
  useNavigate: () => navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', lockTimeoutSeconds: 600, hotkeys: {} },
    error: null,
  }),
}));
const rows = vi.hoisted(() => ({ items: [] as unknown[], hidden: 0 }));
const mockUser = vi.hoisted(() => ({ userId: 'me', permissions: ['incident.read'] }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => mockUser,
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  deletedIncidentListQuery: (params: IncidentListParams) => ({
    queryKey: ['incidents', 'deleted', params],
    queryFn: () =>
      Promise.resolve({
        hiddenArchivedCount: 0,
        page: { items: [], pageNumber: 1, pageSize: 50, totalCount: 0 },
      }),
  }),
  incidentListQuery: (params: IncidentListParams) => ({
    queryKey: ['incidents', 'list', params],
    queryFn: () =>
      Promise.resolve({
        // As the server does: nothing is left out once the status filter asks for archived reports.
        hiddenArchivedCount: params.status ? 0 : rows.hidden,
        page: { items: rows.items, pageNumber: 1, pageSize: 50, totalCount: rows.items.length },
      }),
  }),
}));

const { IncidentListScreen } = await import('./IncidentListScreen');

const base: IncidentListParams = { sort: 'created', desc: true, page: 1, size: 50 };

function show(params: IncidentListParams, mine = mySettingsOf({})) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(mySettingsQuery.queryKey, mine);
  const ui = (p: IncidentListParams) => (
    <QueryClientProvider client={client}>
      <IncidentListScreen params={p} />
    </QueryClientProvider>
  );
  const result = render(ui(params));
  return { show: (p: IncidentListParams) => result.rerender(ui(p)) };
}

beforeEach(() => {
  navigate.mockReset();
  mockUser.permissions = ['incident.read'];
  rows.items = [];
  rows.hidden = 0;
});

describe('IncidentListScreen filters', () => {
  it('keeps the focus in the filter form when its own search changes the address', async () => {
    const view = show(base);
    const box = screen.getByRole('searchbox', { name: /Incident # contains/ });
    await userEvent.type(box, '26-00{Enter}');
    expect(navigate).toHaveBeenCalled();
    // The router answers with the new address: the form is not remounted, so the focus and the text stay.
    view.show({ ...base, q: '26-00' });
    expect(screen.getByRole('searchbox', { name: /Incident # contains/ })).toBe(box);
    expect(box).toHaveFocus();
  });

  it('shows the filters of an address reached from outside the form (Back, a link)', () => {
    const view = show({ ...base, q: '26-00' });
    view.show({ ...base, q: '25-99' });
    expect(screen.getByRole('searchbox', { name: /Incident # contains/ })).toHaveValue('25-99');
  });

  it("shows the first address's filters again after a search and Back to it", async () => {
    const view = show(base);
    await userEvent.type(screen.getByRole('searchbox', { name: /Incident # contains/ }), '26-00{Enter}');
    view.show({ ...base, q: '26-00' });
    view.show(base);
    expect(screen.getByRole('searchbox', { name: /Incident # contains/ })).toHaveValue('');
  });
});

describe('IncidentListScreen starting filter', () => {
  it('leaves the deleted list for the current one with "Show every current report"', () => {
    mockUser.permissions = ['incident.read', 'incident.delete'];
    show({ ...base, status: 'Open', deleted: true }, mySettingsOf({ IncidentListFilter: 'Open' }));
    const link = screen.getByRole('link', { name: 'Show every current report' });
    expect(searchOf(link, { status: 'Open', deleted: true, sort: 'created' })).toEqual({
      sort: 'created',
      everything: true,
    });
  });

  it('is not taken to the deleted list, where every report was a draft', () => {
    mockUser.permissions = ['incident.read', 'incident.delete'];
    show({ ...base, status: 'Open' }, mySettingsOf({ IncidentListFilter: 'Open' }));
    const link = screen.getByRole('link', { name: 'Show deleted reports' });
    expect(searchOf(link, { status: 'Open', sort: 'created' })).toEqual({ sort: 'created', deleted: true, page: 1 });
  });
});

describe('IncidentListScreen columns', () => {
  // The sort by arrests goes with the column (the classic list's "Sort by Arrests", RefusedRecordPageTests until
  // classic retirement A1): the phone width's sort choices are the sortable columns'.
  const arrestSort = () => document.querySelector('option[value="arrests:asc"]');

  it('withholds the Arrests column and its sort from a user who cannot read arrests, never showing zero', async () => {
    show(base);
    expect(await screen.findByRole('columnheader', { name: /Incident #/ })).toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: /Arrests/ })).not.toBeInTheDocument();
    expect(document.querySelector('option[value="created:asc"]')).not.toBeNull();
    expect(arrestSort()).toBeNull();
  });

  it('shows the Arrests column and its sort to a user who can read arrests', async () => {
    mockUser.permissions = ['incident.read', 'arrest.read'];
    show(base);
    expect(await screen.findByRole('columnheader', { name: /Arrests/ })).toBeInTheDocument();
    expect(arrestSort()).not.toBeNull();
  });
});

describe('IncidentListScreen description column', () => {
  const row = (recordNumber: number, description: string | null) => ({
    id: `i${recordNumber}`,
    recordNumber,
    status: 'Draft',
    reviewStatus: 'None',
    isLocked: false,
    createdAtUtc: '2026-11-29T12:00:00Z',
    details: { incidentNum: `26-${recordNumber}`, description },
  });

  it('says "No description yet" for an empty draft, and shows a written description as it is', async () => {
    rows.items = [row(10001, null), row(10002, '  '), row(10003, 'Stolen laptop')];
    show(base);
    expect(await screen.findAllByText('No description yet')).toHaveLength(2);
    expect(screen.getByText('Stolen laptop')).toBeInTheDocument();
  });
});

describe('IncidentListScreen archived note', () => {
  it('says how many archived reports are hidden when no status is chosen', async () => {
    rows.hidden = 3;
    show(base);
    expect(await screen.findByText(/3 archived reports are hidden\./)).toBeInTheDocument();
    // Only the archived reports are all there is: the empty text does not say there are no incidents at all.
    expect(screen.getByText('No current incidents.')).toBeInTheDocument();
    const link = screen.getByRole('link', { name: 'Show archived reports' });
    expect(JSON.parse(link.getAttribute('data-search') ?? '{}')).toEqual({ status: 'Archived', page: 1 });
  });

  it('shows nothing on the deleted list', async () => {
    mockUser.permissions = ['incident.read', 'incident.delete'];
    rows.hidden = 3;
    const view = show(base);
    await screen.findByText(/3 archived reports are hidden\./);
    view.show({ ...base, deleted: true });
    await screen.findByText('No deleted incidents.');
    expect(screen.queryByText(/archived reports? (is|are) hidden/)).not.toBeInTheDocument();
  });

  it('uses the singular for one', async () => {
    rows.hidden = 1;
    show(base);
    expect(await screen.findByText(/1 archived report is hidden\./)).toBeInTheDocument();
  });

  it('shows nothing when none are hidden', async () => {
    show(base);
    await screen.findByText('No incidents yet.');
    expect(screen.queryByText(/archived reports? (is|are) hidden/)).not.toBeInTheDocument();
  });

  it('shows nothing once a status is chosen', async () => {
    rows.hidden = 3;
    show({ ...base, status: 'Open' });
    await screen.findByText('No incidents match your filters.');
    expect(screen.queryByText(/archived reports? (is|are) hidden/)).not.toBeInTheDocument();
  });
});
