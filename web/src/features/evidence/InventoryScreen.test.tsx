// One count with the session and the HTTP client replaced: a keyboard wedge scans shelves and bags, a scan that was not recorded
// waits to be sent again, the count is completed or cancelled, and each line says where its item is.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { CountedItem, Inventory, InventoryLine } from './inventoryApi';
import { locations, settings } from './testEvidence';

const navigate = vi.fn();
interface Move {
  current: { pathname: string };
  next: { pathname: string };
}
let blocks: (move: Move) => boolean = () => false;
const blocker = { status: 'idle', proceed: vi.fn(), reset: vi.fn() };
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: (move: Move) => boolean }) => {
    blocks = shouldBlockFn;
    return blocker;
  },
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
const answers = new Map<string, unknown>();
const sent: Sent[] = [];
const reply = (method: string) => (path: string, init: Sent['init']) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  const data = typeof answer === 'function' ? (answer as (i: Sent['init']) => unknown)(init) : answer;
  if (data instanceof Promise)
    return data.then((d: unknown) => ({ data: d, response: new Response(null, { status: 200 }) }));
  if (data instanceof Error) return Promise.reject(data);
  return Promise.resolve({ data, response: new Response(null, { status: 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));
const bodies = (path: string) => sent.filter((s) => s.path === path && s.method !== 'GET').map((s) => s.init.body);

const { ApiProblem } = await import('../../api/problems');
const { InventoryScreen, mayCancel, mayRun, placeNow } = await import('./InventoryScreen');
const { viewWithDefaults } = await import('./inventorySearch');

const id = '22222222-2222-4222-8222-222222222222';
const one = '/api/v1/evidence-inventories/{id}';

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const shown = render(
    <QueryClientProvider client={client}>
      <InventoryScreen id={id} view={viewWithDefaults({})} />
    </QueryClientProvider>,
  );
  return { ...shown, client };
}

const line = (over: Partial<InventoryLine> = {}): InventoryLine => ({
  sequence: 1,
  tagNumber: 'E26-00042',
  result: 'FoundElsewhere',
  scannedLocationId: 'loc-gen',
  scannedLocationPath: 'Main property room / General shelving',
  recordedAtUtc: '2026-12-10T16:00:00Z',
  recordedByName: 'Terry Technician',
  item: {
    id: 'i1',
    tagOnly: false,
    categoryCode: 'GeneralEvidence',
    statusThen: 'InStorage',
    locationIdThen: 'loc-main',
    locationPathThen: 'Main property room',
    statusNow: 'InStorage',
    locationIdNow: 'loc-main',
    locationPathNow: 'Main property room',
    disposedKindNow: null,
    isReportedMissingNow: false,
  },
  ...over,
});
const count = (over: Partial<Inventory> = {}): Inventory => ({
  id,
  recordNumber: 12,
  kind: 'Inventory',
  status: 'Open',
  locationId: 'loc-main',
  locationPath: 'Main property room',
  openedByUserId: 'tech',
  openedByName: 'Terry Technician',
  openedAtUtc: '2026-12-10T15:00:00Z',
  conductorUserId: 'tech',
  conductorName: 'Terry Technician',
  witnessUserId: null,
  witnessName: null,
  completedAtUtc: null,
  cancelledAtUtc: null,
  closedByName: null,
  cancelReason: null,
  expectedCount: 3,
  totals: {
    stillToFind: 2,
    found: 0,
    foundElsewhere: 1,
    unexpected: 1,
    unknownTag: 0,
    movedDuringCount: 0,
    missing: 0,
    discrepancies: 2,
  },
  show: 'Discrepancies',
  lines: {
    items: [line(), line({ tagNumber: 'E26-00050', result: 'Unexpected', item: null })],
    pageNumber: 1,
    pageSize: 50,
    totalCount: 2,
  } as Inventory['lines'],
  ...over,
});

const field = () => screen.getByRole('textbox', { name: /Scan or type a tag/ });

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  blocker.status = 'idle';
  session.permissions = ['evidence.read', 'evidence.custody', 'records.print', 'picklist.read'];
  answers.set(`GET ${one}`, count());
  answers.set('GET /api/v1/evidence-locations', locations);
  answers.set('GET /api/v1/picklists/{type}', [{ id: 'c', value: 'GeneralEvidence', label: 'General evidence' }]);
  answers.set(`POST ${one}/scans`, (init: Sent['init']) => ({
    id,
    linesAdded: 1,
    tags: (init.body as { tags: string[] }).tags.map((tagNumber) => ({ tagNumber, result: 'Found' })),
  }));
});

describe('InventoryScreen', () => {
  it('shows what must be resolved, an item the reader may not see by its tag alone', async () => {
    const { container } = show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Inventory 12' })).toBeInTheDocument();
    const table = screen.getByRole('grid', { name: 'Discrepancies' });
    expect(within(table).getByText('Found elsewhere')).toBeInTheDocument();
    expect(within(table).getByText('Not shown to you')).toBeInTheDocument();
    expect(within(table).queryByRole('link', { name: 'E26-00050' })).not.toBeInTheDocument();
    // Its report prints only once it is completed.
    expect(screen.queryByRole('button', { name: /discrepancy report/ })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('counts an item under a legal hold as a tag on a shelf', async () => {
    const held = {
      ...Object.fromEntries(Object.keys(line().item ?? {}).map((key) => [key, null])),
      id: 'i7',
      tagOnly: true as const,
      locationIdNow: 'loc-gen',
      locationPathNow: 'Main property room / General shelving',
    };
    answers.set(
      `GET ${one}`,
      count({
        lines: {
          items: [
            line({
              tagNumber: 'E26-00077',
              result: 'Missing',
              scannedLocationId: null,
              scannedLocationPath: null,
              item: held,
            }),
          ],
          pageNumber: 1,
          pageSize: 50,
          totalCount: 1,
        } as Inventory['lines'],
      }),
    );
    show();
    const table = await screen.findByRole('grid', { name: 'Discrepancies' });
    const row = (await within(table).findByText('E26-00077')).closest('[role="row"]') as HTMLElement;
    expect([...row.querySelectorAll('[role="rowheader"], [role="gridcell"]')].map((c) => c.textContent)).toEqual([
      'E26-00077',
      'Missing',
      'CategoryLegal hold',
      'Scanned inNot scanned',
      'System had it in—',
      'NowMain property room / General shelving',
    ]);
  });

  it('records each scan where the last location label was scanned, and says what the count makes of it', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('heading', { level: 1, name: 'Inventory 12' });
    // The scanner types where the focus is: the tag field has it once the count opens.
    expect(field()).toHaveFocus();
    await u.keyboard('e26-00041{Enter}');
    const list = await screen.findByRole('list', { name: 'Scanned here, newest first' });
    expect(within(list).getByText('E26-00041')).toBeInTheDocument();
    await u.type(field(), 'LOC:MAIN-GEN{Enter}');
    expect(screen.getByText(/Now scanning in General shelving \(MAIN-GEN\)/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Where you are/ })).toHaveTextContent('General shelving');
    await u.type(field(), 'E26-00042{Enter}');
    await waitFor(() => expect(within(list).getAllByRole('listitem')).toHaveLength(2));
    expect(within(list).getAllByRole('listitem')[0]).toHaveTextContent('E26-00042');
    expect(screen.getByText(/Tag E26-00042: found in General shelving\. 2 recorded\./)).toHaveAttribute(
      'role',
      'status',
    );
    expect(bodies(`${one}/scans`)).toEqual([
      { locationId: 'loc-main', tags: ['E26-00041'] },
      { locationId: 'loc-gen', tags: ['E26-00042'] },
    ]);
    // A shelf outside the count: what is scanned there is not recorded under the shelf before.
    await u.type(field(), 'LOC:ANNEX{Enter}E26-00043{Enter}');
    expect(screen.getByText(/^Not recorded: E26-00043\. ANNEX is not a location of this count/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Where you are/ })).toHaveTextContent('Choose where you are');
    expect(bodies(`${one}/scans`)).toHaveLength(2);
    await u.type(field(), 'LOC:MAIN{Enter}E26-00043{Enter}');
    await waitFor(() => expect(bodies(`${one}/scans`)).toHaveLength(3));
    expect(bodies(`${one}/scans`)[2]).toEqual({ locationId: 'loc-main', tags: ['E26-00043'] });
    expect(screen.queryByText(/ANNEX is not a location/)).not.toBeInTheDocument();
  });

  it('gives the focus back to the tag field after a shelf is chosen, so the next scan is not lost', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('heading', { level: 1, name: 'Inventory 12' });
    const where = () => screen.getByRole('button', { name: /Where you are/ });
    await u.click(where());
    await u.click(await screen.findByRole('option', { name: /General shelving/ }));
    await waitFor(() => expect(field()).toHaveFocus());
    await u.keyboard('E26-00041{Enter}');
    await waitFor(() => expect(bodies(`${one}/scans`)).toEqual([{ locationId: 'loc-gen', tags: ['E26-00041'] }]));
    // Also when none was known, after the label of a shelf outside the count.
    await u.keyboard('LOC:ANNEX{Enter}');
    expect(where()).toHaveTextContent('Choose where you are');
    await u.click(where());
    await u.click(await screen.findByRole('option', { name: /General shelving/ }));
    await waitFor(() => expect(field()).toHaveFocus());
    expect(where()).toHaveTextContent('General shelving');
    await u.keyboard('E26-00042{Enter}');
    await waitFor(() => expect(bodies(`${one}/scans`)).toHaveLength(2));
    expect(bodies(`${one}/scans`)[1]).toEqual({ locationId: 'loc-gen', tags: ['E26-00042'] });
  });

  it('gives the focus back to the tag field when the count is kept open, or the page kept', async () => {
    const u = userEvent.setup();
    const { rerender, client } = show();
    await u.click(await screen.findByRole('button', { name: 'Complete the inventory' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Complete the inventory?' });
    await u.click(within(ask).getByRole('button', { name: 'Keep counting' }));
    await waitFor(() => expect(field()).toHaveFocus());
    await u.keyboard('E26-00041{Enter}');
    await waitFor(() => expect(bodies(`${one}/scans`)).toHaveLength(1));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();

    await u.click(screen.getByRole('button', { name: 'Cancel the inventory' }));
    const dialog = await screen.findByRole('dialog', { name: 'Cancel the inventory' });
    await u.click(within(dialog).getByRole('button', { name: 'Keep it open' }));
    await waitFor(() => expect(field()).toHaveFocus());

    blocker.status = 'blocked';
    blocker.reset.mockImplementation(() => {
      blocker.status = 'idle';
    });
    const again = () =>
      rerender(
        <QueryClientProvider client={client}>
          <InventoryScreen id={id} view={viewWithDefaults({})} />
        </QueryClientProvider>,
      );
    again();
    const leaving = await screen.findByRole('alertdialog', { name: /Leave before the scans/ });
    await u.click(within(leaving).getByRole('button', { name: 'Stay' }));
    again();
    await waitFor(() => expect(field()).toHaveFocus());
  });

  it('takes a scan while the totals are read before completing, and then does not ask', async () => {
    const u = userEvent.setup();
    show();
    const complete = await screen.findByRole('button', { name: 'Complete the inventory' });
    let read = () => {};
    let recorded = () => {};
    answers.set(`GET ${one}`, () => new Promise((resolve) => (read = () => resolve(count()))));
    answers.set(
      `POST ${one}/scans`,
      () => new Promise((resolve) => (recorded = () => resolve({ id, linesAdded: 1, tags: [] }))),
    );
    await u.click(complete);
    await u.keyboard('E26-00041{Enter}');
    await waitFor(() => expect(bodies(`${one}/scans`)).toHaveLength(1));
    read();
    await waitFor(() => expect(complete).not.toHaveAttribute('data-pending'));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(bodies(`${one}/complete`)).toEqual([]);
    recorded();
  });

  it('does not ask to complete while a tag stands in the field, so no half of one is joined to the next', async () => {
    const u = userEvent.setup();
    show();
    const complete = await screen.findByRole('button', { name: 'Complete the inventory' });
    await waitFor(() => expect(sent.some((s) => s.path === '/api/v1/evidence-locations')).toBe(true));
    let read = () => {};
    answers.set(`GET ${one}`, () => new Promise((resolve) => (read = () => resolve(count()))));
    await u.click(complete);
    await u.keyboard('E26-');
    read();
    expect(await screen.findByText(/E26- was in the tag field, not entered yet/)).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    await u.keyboard('00041{Enter}');
    await waitFor(() => expect(bodies(`${one}/scans`)).toEqual([{ locationId: 'loc-main', tags: ['E26-00041'] }]));
    answers.set(`GET ${one}`, count());
    await waitFor(() => expect(complete).toBeEnabled());
    await u.click(complete);
    expect(await screen.findByRole('alertdialog', { name: 'Complete the inventory?' })).toBeInTheDocument();
    expect(screen.queryByText(/not entered yet/)).not.toBeInTheDocument();
  });

  it('records each tag of a pasted list in the location whose label comes before it', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('heading', { level: 1, name: 'Inventory 12' });
    await waitFor(() => expect(sent.some((s) => s.path === '/api/v1/evidence-locations')).toBe(true));
    await u.click(field());
    await u.paste('E26-00041\nLOC:MAIN-GEN\nE26-00042\nE26-00043\nLOC:MAIN\nE26-00044\n');
    await waitFor(() => expect(bodies(`${one}/scans`)).toHaveLength(3));
    expect(bodies(`${one}/scans`)).toEqual([
      { locationId: 'loc-main', tags: ['E26-00041'] },
      { locationId: 'loc-gen', tags: ['E26-00042', 'E26-00043'] },
      { locationId: 'loc-main', tags: ['E26-00044'] },
    ]);
  });

  it('keeps scans that were not recorded, in order, and sends them again', async () => {
    const u = userEvent.setup();
    const answer = answers.get(`POST ${one}/scans`);
    answers.set(`POST ${one}/scans`, new ApiProblem(503, { title: 'The server is busy.' }));
    show();
    await screen.findByRole('heading', { level: 1, name: 'Inventory 12' });
    await u.type(field(), 'E26-00041{Enter}');
    expect(await screen.findByText(/1 scanned but not recorded/)).toBeInTheDocument();
    await u.type(field(), 'E26-00042{Enter}');
    expect(await screen.findByText(/2 waiting to be recorded/)).toBeInTheDocument();
    expect(bodies(`${one}/scans`)).toHaveLength(1);
    // Nothing is completed past a scan still waiting.
    expect(screen.getByRole('button', { name: 'Complete the inventory' })).toBeDisabled();
    answers.set(`POST ${one}/scans`, answer);
    await u.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(bodies(`${one}/scans`)).toHaveLength(2));
    expect(bodies(`${one}/scans`)[1]).toEqual({ locationId: 'loc-main', tags: ['E26-00041', 'E26-00042'] });
    await waitFor(() => expect(screen.queryByText(/waiting to be recorded/)).not.toBeInTheDocument());
    expect(field()).toHaveFocus();
  });

  it('keeps the scans waiting when another tab of the count is opened, also one that cannot be loaded', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${one}/scans`, new ApiProblem(503, { title: 'The server is busy.' }));
    answers.set(`GET ${one}`, (init: Sent['init']) =>
      init.params?.query?.show === 'Found' ? new ApiProblem(503, { title: 'The server is busy.' }) : count(),
    );
    const { rerender, client } = show();
    await screen.findByRole('heading', { level: 1, name: 'Inventory 12' });
    await u.type(field(), 'E26-00041{Enter}');
    expect(await screen.findByText(/1 scanned but not recorded/)).toBeInTheDocument();
    const here = { pathname: `/evidence/inventories/${id}` };
    expect(blocks({ current: here, next: here })).toBe(false);
    expect(blocks({ current: here, next: { pathname: '/evidence' } })).toBe(true);
    rerender(
      <QueryClientProvider client={client}>
        <InventoryScreen id={id} view={viewWithDefaults({ show: 'Found' })} />
      </QueryClientProvider>,
    );
    expect(await screen.findByText(/Could not load these tags/)).toBeInTheDocument();
    expect(screen.getByText(/1 scanned but not recorded/)).toBeInTheDocument();
  });

  it('takes what it could not read out of the field, so it is never joined to the next scan', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('heading', { level: 1, name: 'Inventory 12' });
    await u.type(field(), '41{Enter}');
    expect(field()).toHaveValue('');
    expect(screen.getByText(/41 is not a tag/)).toBeInTheDocument();
    await u.keyboard('E26-00041{Enter}');
    await waitFor(() => expect(bodies(`${one}/scans`)).toEqual([{ locationId: 'loc-main', tags: ['E26-00041'] }]));
    expect(screen.queryByText(/41 is not a tag/)).not.toBeInTheDocument();
  });

  it('names the scans not recorded, drops only the batch refused, and keeps the rest when the count is closed', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('heading', { level: 1, name: 'Inventory 12' });
    const refusal = new ApiProblem(422, { title: 'Refused.', detail: 'That location was taken out of use.' });
    answers.set(`POST ${one}/scans`, refusal);
    await u.type(field(), 'E26-00041{Enter}LOC:MAIN-GEN{Enter}E26-00042{Enter}');
    const list = await screen.findByRole('list', { name: 'Scanned but not recorded' });
    expect(
      within(list)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['E26-00041Main property room', 'E26-00042General shelving']);
    await u.click(screen.getByRole('button', { name: 'Drop E26-00041' }));
    // The next one goes out by itself, and is refused in turn.
    await waitFor(() => expect(bodies(`${one}/scans`)).toHaveLength(2));
    expect(bodies(`${one}/scans`)[1]).toEqual({ locationId: 'loc-gen', tags: ['E26-00042'] });
    expect(await screen.findByRole('button', { name: 'Drop E26-00042' })).toBeInTheDocument();
    // Someone else completes the count: the next refusal reads it again.
    answers.set(
      `GET ${one}`,
      count({ status: 'Completed', completedAtUtc: '2026-12-10T18:00:00Z', closedByName: 'Ivy' }),
    );
    await u.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText(/never recorded is not in it/)).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Scanned but not recorded' })).toHaveTextContent('E26-00042');
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Drop E26-00042' }));
    await waitFor(() => expect(screen.queryByText(/never recorded is not in it/)).not.toBeInTheDocument());
  });

  it('completes after saying how many were never scanned, then prints the discrepancy report', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${one}/complete`, () => {
      answers.set(
        `GET ${one}`,
        count({ status: 'Completed', completedAtUtc: '2026-12-10T18:00:00Z', closedByName: 'Terry' }),
      );
      return undefined;
    });
    show();
    await u.click(await screen.findByRole('button', { name: 'Complete the inventory' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Complete the inventory?' });
    expect(ask).toHaveTextContent('2 items expected here were not scanned');
    await u.click(within(ask).getByRole('button', { name: 'Complete the inventory' }));
    expect(await screen.findByText(/The inventory is completed/)).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Print the discrepancy report' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /Scan or type a tag/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: /Still to find/ })).not.toBeInTheDocument();
  });

  it('cancels only with a reason', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${one}/cancel`, undefined);
    show();
    await u.click(await screen.findByRole('button', { name: 'Cancel the inventory' }));
    const dialog = await screen.findByRole('dialog', { name: 'Cancel the inventory' });
    await u.click(within(dialog).getByRole('button', { name: 'Cancel the inventory' }));
    expect(within(dialog).getByText('Say why it is cancelled.')).toBeInTheDocument();
    await u.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Wrong room');
    await u.click(within(dialog).getByRole('button', { name: 'Cancel the inventory' }));
    await waitFor(() => expect(bodies(`${one}/cancel`)).toEqual([{ reason: 'Wrong room' }]));
    expect(await screen.findByText('The inventory is cancelled.')).toBeInTheDocument();
  });

  it('leaves an audit to its conductor, and its cancelling to who may audit', () => {
    const who = (userId: string, ...permissions: string[]) =>
      ({ userId, permissions }) as unknown as Parameters<typeof mayRun>[1];
    const audit = count({ kind: 'Audit', conductorUserId: 'auditor' });
    expect(mayRun(audit, who('auditor', 'evidence.audit'))).toBe(true);
    expect(mayRun(audit, who('other', 'evidence.audit'))).toBe(false);
    expect(mayRun(audit, who('auditor', 'evidence.custody'))).toBe(false);
    expect(mayCancel(audit, who('other', 'evidence.audit'))).toBe(true);
    expect(mayCancel(audit, who('tech', 'evidence.custody'))).toBe(false);
    // An inventory left open keeps an audit out, so an auditor may cancel it, and any custodian may run it.
    expect(mayRun(count(), who('other', 'evidence.custody'))).toBe(true);
    expect(mayRun(count(), who('auditor', 'evidence.audit'))).toBe(false);
    expect(mayCancel(count(), who('auditor', 'evidence.audit'))).toBe(true);
  });

  it('says what waits for a second person, never only the shelf', () => {
    const item = line().item as Extract<CountedItem, { tagOnly: false }>;
    expect(placeNow(item)).toBe('Main property room');
    expect(placeNow({ ...item, isReportedMissingNow: true })).toBe(
      'Main property room; reported missing, not confirmed yet',
    );
    expect(placeNow({ ...item, disposedKindNow: 'Destroyed' })).toBe(
      'Recorded as destroyed from Main property room, not confirmed by the witness yet',
    );
    expect(placeNow({ ...item, statusNow: 'CheckedOut', locationPathNow: null })).toBe('Checked out');
  });
});
