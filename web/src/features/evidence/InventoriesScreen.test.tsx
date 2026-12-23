// The counts' list and the form that opens one, with the session, the router and the HTTP client replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { listWithDefaults } from './inventorySearch';
import type { InventoryListParams } from './inventoryApi';
import { locations, settings } from './testEvidence';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));
const session = { userId: 'tech', displayName: 'Terry Technician', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));

interface Sent {
  method: string;
  path: string;
  init: { body?: unknown; params?: { path?: Record<string, string>; query?: Record<string, unknown> } };
}
// The people list never has the user reading it.
const people = [
  { userId: 'cora', name: 'Cora Custodian', isCustodian: true },
  { userId: 'inv', name: 'Ivy Investigator', isCustodian: false },
];
// The witness may be anyone of the agency: a commander is on neither list of who handles evidence.
const witnesses = [...people.map(({ userId, name }) => ({ userId, name })), { userId: 'cap', name: 'Casey Captain' }];
const answers = new Map<string, unknown>();
const sent: Sent[] = [];
const reply = (method: string) => (path: string, init: Sent['init']) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  const data = typeof answer === 'function' ? (answer as (i: Sent['init']) => unknown)(init) : answer;
  if (data instanceof Error) return Promise.reject(data);
  return Promise.resolve({ data, response: new Response(null, { status: 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));
const bodies = (path: string) => sent.filter((s) => s.path === path && s.method !== 'GET').map((s) => s.init.body);

const { ApiProblem } = await import('../../api/problems');
const { InventoriesScreen } = await import('./InventoriesScreen');

function show(params: InventoryListParams = listWithDefaults({})) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <InventoriesScreen params={params} />
    </QueryClientProvider>,
  );
}

const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: RegExp | string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

const counts = '/api/v1/evidence-inventories';

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  navigate.mockReset();
  session.permissions = ['evidence.read', 'evidence.custody'];
  answers.set('GET /api/v1/evidence-locations', locations);
  answers.set('GET /api/v1/evidence/people', people);
  answers.set(`GET ${counts}/witnesses`, witnesses);
  answers.set(`GET ${counts}`, {
    items: [
      {
        id: 'c1',
        recordNumber: 12,
        kind: 'Inventory',
        status: 'Completed',
        locationId: 'loc-main',
        locationPath: 'Main property room',
        conductorUserId: 'tech',
        conductorName: 'Terry Technician',
        openedAtUtc: '2026-12-10T15:00:00Z',
        completedAtUtc: '2026-12-10T17:00:00Z',
        cancelledAtUtc: null,
        closedByName: 'Terry Technician',
        expectedCount: 40,
        discrepancyCount: 2,
      },
    ],
    pageNumber: 1,
    pageSize: 50,
    totalCount: 1,
  });
});

describe('InventoriesScreen', () => {
  it('lists the counts, newest first, and offers a reader no count to open', async () => {
    session.permissions = ['evidence.read'];
    const { container } = show();
    const table = await screen.findByRole('grid', { name: 'Counts' });
    expect(await within(table).findByText('Inventory 12')).toBeInTheDocument();
    expect(within(table).getByText('Main property room')).toBeInTheDocument();
    expect(sent.find((s) => s.path === counts)?.init.params?.query).toMatchObject({ Sort: 'opened', Descending: true });
    expect(screen.queryByRole('button', { name: 'Open a count' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Kind/ })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('opens an inventory conducted by another custodian, with a witness, and goes to it', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${counts}`, { id: 'c2', recordNumber: 13, expectedCount: 40 });
    const { container } = show();
    await u.click(await screen.findByRole('button', { name: 'Open a count' }));
    await u.click(screen.getByRole('button', { name: 'Open the inventory' }));
    expect(screen.getAllByText('Choose the location to count.').length).toBeGreaterThan(0);
    expect(bodies(counts)).toEqual([]);
    expect((await axe(container)).violations).toEqual([]);
    await choose(u, /Location to count/, 'Main property room (MAIN)');
    await u.click(screen.getByRole('button', { name: /Conducted by/ }));
    expect(await screen.findByRole('option', { name: 'Cora Custodian' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Casey Captain' })).not.toBeInTheDocument();
    await u.keyboard('{Escape}');
    await choose(u, /Conducted by/, 'Cora Custodian');
    await choose(u, /Witness/, 'Cora Custodian');
    await u.click(screen.getByRole('button', { name: 'Open the inventory' }));
    expect(screen.getAllByText(/someone other than who conducts it/).length).toBeGreaterThan(0);
    await choose(u, /Witness/, 'Casey Captain');
    await u.click(screen.getByRole('button', { name: 'Open the inventory' }));
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({
        to: '/evidence/inventories/$inventoryId',
        params: { inventoryId: 'c2' },
      }),
    );
    expect(bodies(counts)).toEqual([
      { kind: 'Inventory', locationId: 'loc-main', conductorUserId: 'cora', witnessUserId: 'cap' },
    ]);
  });

  it('lets who opens it for another custodian be its witness, and not once they conduct it themselves', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${counts}`, { id: 'c2', recordNumber: 13, expectedCount: 40 });
    show();
    await u.click(await screen.findByRole('button', { name: 'Open a count' }));
    await choose(u, /Location to count/, 'Main property room (MAIN)');
    await u.click(screen.getByRole('button', { name: /Witness/ }));
    expect(await screen.findByRole('option', { name: 'Ivy Investigator' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Me (Terry Technician)' })).not.toBeInTheDocument();
    await u.keyboard('{Escape}');
    await choose(u, /Conducted by/, 'Cora Custodian');
    await choose(u, /Witness/, 'Me (Terry Technician)');
    await choose(u, /Conducted by/, 'Me (Terry Technician)');
    expect(screen.getByRole('button', { name: /Witness/ })).toHaveTextContent('No witness');
    await choose(u, /Conducted by/, 'Cora Custodian');
    await choose(u, /Witness/, 'Me (Terry Technician)');
    await u.click(screen.getByRole('button', { name: 'Open the inventory' }));
    await waitFor(() =>
      expect(bodies(counts)).toEqual([
        { kind: 'Inventory', locationId: 'loc-main', conductorUserId: 'cora', witnessUserId: 'tech' },
      ]),
    );
  });

  it('opens an audit as its conductor, and shows the refusal of one who handled the evidence', async () => {
    session.permissions = ['evidence.read', 'evidence.audit'];
    const u = userEvent.setup();
    answers.set(
      `POST ${counts}`,
      new ApiProblem(422, { code: 'evidence-inventory.not-independent', detail: 'You have handled evidence here.' }),
    );
    show();
    await u.click(await screen.findByRole('button', { name: 'Open a count' }));
    expect(screen.getByText(/You conduct the audit/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Conducted by/ })).not.toBeInTheDocument();
    await choose(u, /Location to count/, 'Main property room (MAIN)');
    await u.click(screen.getByRole('button', { name: 'Open the audit' }));
    expect(await screen.findByText(/You have handled evidence here/)).toBeInTheDocument();
    expect(bodies(counts)).toEqual([
      { kind: 'Audit', locationId: 'loc-main', conductorUserId: null, witnessUserId: null },
    ]);
  });
});
