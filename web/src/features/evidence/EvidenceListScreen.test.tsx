// The evidence list with the router and the HTTP client replaced: its rows, its tabs and filters in the URL, and the
// filters each tab sends.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { EvidenceListParams } from './api';
import { aListItem, aTagOnlyItem, locations, settings } from './testEvidence';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
}));
const session = { userId: 'tech', permissions: ['evidence.read', 'evidence.custody', 'picklist.read'] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));

const answers = new Map<string, unknown>();
const sent: { method: string; path: string; init: { params?: { query?: Record<string, unknown> }; body?: unknown } }[] =
  [];
const reply =
  (method: string) => (path: string, init: { params?: { query?: Record<string, unknown> }; body?: unknown }) => {
    sent.push({ method, path, init });
    const answer = answers.get(`${method} ${path}`);
    return Promise.resolve({ data: answer, response: new Response(null, { status: 200 }) });
  };
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));
/** Each file asked for, by the name it would be saved under. */
const saved: string[] = [];
vi.mock('../../api/download', () => ({
  fetchFile: async (send: () => Promise<unknown>, fileName: string) => {
    await send();
    return { blob: new Blob(), fileName };
  },
  saveFile: (file: { fileName: string }) => saved.push(file.fileName),
}));

const { EvidenceListScreen } = await import('./EvidenceListScreen');
const { withDefaults } = await import('./listSearch');

function show(params: EvidenceListParams) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <EvidenceListScreen params={params} />
    </QueryClientProvider>,
  );
}

const lastListQuery = () => sent.filter((s) => s.path === '/api/v1/evidence').at(-1)?.init.params?.query;

beforeEach(() => {
  navigate.mockReset();
  sent.length = 0;
  answers.set('GET /api/v1/evidence-locations', locations);
  answers.set('GET /api/v1/picklists/{type}', [{ id: 'c', value: 'GeneralEvidence', label: 'General evidence' }]);
  answers.set('GET /api/v1/evidence', {
    items: [
      aListItem(),
      aListItem({
        id: 'id-2',
        tagNumber: 'E26-00043',
        status: 'CheckedOut',
        locationId: null,
        locationPath: null,
        holderUserId: 'inv',
        holderUserName: 'Ivy Investigator',
        dueOn: '2026-12-01',
      }),
    ],
    pageNumber: 1,
    pageSize: 50,
    totalCount: 2,
  });
});

describe('EvidenceListScreen', () => {
  it('lists each item’s tag, status, category and place, and says a checkout is overdue', async () => {
    const { container } = show(withDefaults({}));
    const table = await screen.findByRole('grid', { name: 'Evidence: All evidence' });
    await within(table).findByText('E26-00042');
    expect(within(table).getAllByText('General evidence').length).toBe(2);
    expect(within(table).getByText('Main property room / General shelving')).toBeInTheDocument();
    expect(within(table).getByText('Checked out to Ivy Investigator')).toBeInTheDocument();
    expect(within(table).getByText('Overdue')).toBeInTheDocument();
    expect(screen.getByText('2 items')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('tells an item under a legal hold by its tag and its shelf, and leaves the rest of its row blank', async () => {
    answers.set('GET /api/v1/evidence', {
      items: [
        aListItem(),
        aTagOnlyItem(),
        aTagOnlyItem({ id: 'id-3', tagNumber: 'E26-00078', locationId: null, locationPath: null }),
      ],
      pageNumber: 1,
      pageSize: 50,
      totalCount: 3,
    });
    show(withDefaults({}));
    const table = await screen.findByRole('grid', { name: 'Evidence: All evidence' });
    const cells = async (tag: string) => {
      const row = (await within(table).findByText(tag)).closest('[role="row"]') as HTMLElement;
      return [...row.querySelectorAll('[role="rowheader"], [role="gridcell"]')].map((c) => c.textContent);
    };
    // Each cell carries its column's name for the cards of a narrow screen.
    expect(await cells('E26-00077')).toEqual([
      'E26-00077',
      'Legal hold',
      'Category—',
      'WhereMain property room / General shelving',
      'Intake recorded—',
      'Due back—',
    ]);
    expect(await cells('E26-00078')).toEqual([
      'E26-00078',
      'Legal hold',
      'Category—',
      'WhereNot on a shelf',
      'Intake recorded—',
      'Due back—',
    ]);
  });

  it('asks for the user’s own items on "Held by me", and the oldest due first on "Overdue"', async () => {
    show(withDefaults({ tab: 'mine' }));
    await waitFor(() => expect(lastListQuery()).toMatchObject({ HeldByMe: true, Sort: 'intake', Descending: true }));
    show(withDefaults({ tab: 'overdue' }));
    await waitFor(() => expect(lastListQuery()).toMatchObject({ Overdue: true, Sort: 'due', Descending: false }));
  });

  it('puts a tab and the filters in the address, from the first page', async () => {
    const u = userEvent.setup();
    show(withDefaults({ page: 3 }));
    await u.click(await screen.findByRole('tab', { name: 'Overdue' }));
    const reducer = navigate.mock.calls.at(-1)?.[0].search as (p: object) => object;
    expect(reducer({ page: 3, sort: 'tag' })).toEqual({
      tab: 'overdue',
      page: undefined,
      sort: undefined,
      desc: undefined,
    });

    await u.click(screen.getByRole('button', { name: /^Every status/ }));
    await u.click(await screen.findByRole('option', { name: 'Checked out' }));
    await u.click(screen.getByRole('button', { name: 'Search' }));
    const filters = navigate.mock.calls.at(-1)?.[0].search as (p: object) => object;
    expect(filters({ page: 3 })).toEqual({
      status: 'CheckedOut',
      reason: undefined,
      location: undefined,
      page: undefined,
    });
  });

  it('lists what is missing on its own tab, which has no status to choose', async () => {
    show(withDefaults({ tab: 'missing' }));
    await waitFor(() => expect(lastListQuery()).toMatchObject({ Status: 'Missing' }));
    expect(screen.queryByRole('button', { name: /status/i })).not.toBeInTheDocument();
  });

  it('exports what the list shows, only with records.export', async () => {
    const u = userEvent.setup();
    const { unmount } = show(withDefaults({ tab: 'mine' }));
    await screen.findByRole('grid', { name: /^Evidence/ });
    expect(screen.queryByRole('button', { name: /Export/ })).not.toBeInTheDocument();
    unmount();
    session.permissions = [...session.permissions, 'records.export'];
    show(withDefaults({ tab: 'mine' }));
    await u.click(await screen.findByRole('button', { name: /Export/ }));
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(sent.find((s) => s.path === '/api/v1/evidence/export')?.init.body).toMatchObject({ heldByMe: true });
  });

  it('lists what has been kept long enough with the day and the rules, and no filter, sort or export', async () => {
    session.permissions = ['evidence.read', 'evidence.custody', 'picklist.read', 'records.export'];
    answers.set('GET /api/v1/evidence/eligible', {
      items: [
        { item: aListItem(), retention: { eligibleOn: '2026-12-01', rules: ['Intake:180'], law: [] } },
        {
          item: aListItem({ id: 'id-2', tagNumber: 'E26-00043' }),
          retention: { eligibleOn: null, rules: ['ReportClosed:30'], law: [] },
        },
      ],
      pageNumber: 1,
      pageSize: 50,
      totalCount: 2,
    });
    const { container } = show(withDefaults({ tab: 'eligible' }));
    const table = await screen.findByRole('grid', { name: 'Evidence: Kept long enough' });
    expect(await within(table).findByText('Dec 1, 2026')).toBeInTheDocument();
    expect(within(table).getByText('180 days from its intake')).toBeInTheDocument();
    // Listed, so its day has come: the day is withheld, which says nothing of sign-offs (D24).
    expect(within(table).getByText('Not shown: a related report decides it')).toBeInTheDocument();
    expect(screen.queryByRole('search')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /CSV/ })).not.toBeInTheDocument();
    expect(lastListQuery()).toBeUndefined();
    expect((await axe(container)).violations).toEqual([]);
  });
});
