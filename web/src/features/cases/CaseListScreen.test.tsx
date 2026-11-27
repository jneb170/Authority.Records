// The Cases page with the router and the API replaced: the tab it opens on, keyboard tab changes, the search kept out
// of the URL, the queue columns, values withheld for a reader who cannot read arrests, and the caseload.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { CaseCounts, CaseListItem, CaseQueueParams } from './api';
import { caseRow, counts } from './fixtures';

type Nav = { search: (prev: object) => Record<string, unknown> };
const navigate = vi.fn<(nav: Nav) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

let theCounts: CaseCounts = counts();
let rows: CaseListItem[] = [];
let total: number | undefined;
const asked: CaseQueueParams[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  caseCountsQuery: { queryKey: ['cases', 'counts'], queryFn: () => Promise.resolve(theCounts) },
  caseQueueQuery: (params: CaseQueueParams) => ({
    queryKey: ['cases', 'queue', params],
    queryFn: () => {
      asked.push(params);
      return Promise.resolve({ items: rows, pageNumber: 1, pageSize: 50, totalCount: total ?? rows.length });
    },
  }),
  myTasksQuery: { queryKey: ['cases', 'my-tasks'], queryFn: () => Promise.resolve([]) },
  caseloadQuery: {
    queryKey: ['cases', 'caseload'],
    queryFn: () =>
      Promise.resolve([
        {
          investigatorUserId: 'u1',
          investigatorName: 'Dana Whitfield',
          active: 3,
          pending: 1,
          total: 4,
          oldestDays: 40,
          stalled: 1,
          overdue: 0,
        },
      ]),
  },
}));

const { CaseListScreen } = await import('./CaseListScreen');
type Params = Parameters<typeof CaseListScreen>[0]['params'];

function mount(params: Partial<Params> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <CaseListScreen params={{ queue: undefined, page: 1, size: 50, ...params }} />
    </QueryClientProvider>,
  );
}

const supervisor = ['case.read', 'case.work', 'case.supervise'];

/**
 * A tab's accessible name, which is its visible text: jsdom leaves out the space Chromium puts between the tab's flex
 * items ("All open0" here, "All open 0" in the browser), so both are compared without spaces.
 */
const tabName = (expected: string) => (name: string) => name.replace(/\s+/g, '') === expected.replace(/\s+/g, '');

beforeEach(() => {
  navigate.mockClear();
  asked.length = 0;
  rows = [];
  total = undefined;
  theCounts = counts();
  permissions = ['case.read'];
});

describe('the Cases page', () => {
  it("opens a supervisor with no cases of their own on the requests waiting, and says it's their request", async () => {
    permissions = supervisor;
    theCounts = counts({ awaitingApproval: 1, toScreen: 2 });
    rows = [
      caseRow({
        pendingRequestKind: 'Close',
        pendingRequestDisposition: 'Unfounded',
        pendingRequestedByUserId: 'me',
        pendingRequestedByName: 'Me Myself',
        pendingRequestedAtUtc: '2026-11-25T10:00:00',
      }),
    ];
    const { container } = mount();
    expect(
      await screen.findByRole('tab', { name: tabName('Awaiting approval 1 waiting'), selected: true }),
    ).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: tabName('To screen 2 waiting') })).toBeInTheDocument();
    const table = await screen.findByRole('grid', { name: 'Cases: Awaiting approval' });
    expect(await within(table).findByText('Unfounded')).toBeInTheDocument();
    expect(within(table).getByText('You asked')).toBeInTheDocument();
    expect(asked.at(-1)).toMatchObject({ queue: 'approvals', page: 1, size: 50 });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('moves between tabs with the arrows without opening each one, and opens one on Enter', async () => {
    mount({ queue: 'open' });
    const open = await screen.findByRole('tab', { name: tabName('All open 0'), selected: true });
    open.focus();
    await userEvent.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: tabName('Overdue 0') })).toHaveFocus();
    expect(navigate).not.toHaveBeenCalled();
    await userEvent.keyboard('{Enter}');
    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate.mock.calls[0]?.[0].search({ queue: 'open', page: 3 })).toEqual({
      queue: 'overdue',
      page: undefined,
    });
  });

  it('keeps the tab it chose when the counts change, and writes it into the URL with a page', async () => {
    permissions = supervisor;
    theCounts = counts({ awaitingApproval: 1 });
    total = 120;
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <CaseListScreen params={{ queue: undefined, page: 1, size: 50 }} />
      </QueryClientProvider>,
    );
    await screen.findByRole('tab', { name: tabName('Awaiting approval 1 waiting'), selected: true });
    // Another supervisor approves the last request; the counts are read again.
    theCounts = counts({ toScreen: 2 });
    await client.invalidateQueries({ queryKey: ['cases', 'counts'] });
    await screen.findByRole('tab', { name: tabName('To screen 2 waiting') });
    expect(screen.getByRole('tab', { name: tabName('Awaiting approval 0'), selected: true })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /next page/i }));
    expect(navigate.mock.calls.at(-1)?.[0].search({})).toMatchObject({ queue: 'approvals' });
  });

  it('sends the typed search in the request, never in the URL', async () => {
    mount({ queue: 'open' });
    await userEvent.type(await screen.findByRole('searchbox', { name: 'Case number or summary' }), 'garage{Enter}');
    await screen.findByRole('button', { name: 'Clear' });
    expect(asked.at(-1)).toMatchObject({ queue: 'open', search: 'garage' });
    for (const [nav] of navigate.mock.calls) expect(JSON.stringify(nav.search({}))).not.toContain('garage');
  });

  it('shows a To file row whose reasons are withheld as "To file", and no custody, never "none"', async () => {
    theCounts = counts({ toFile: 1, toFileInCustodyOverdue: null });
    rows = [caseRow({ unfiledArrestAtUtc: null, daysInCustodyUnfiled: null, isInCustodyFilingOverdue: null })];
    mount({ queue: 'filing' });
    const table = await screen.findByRole('grid', { name: 'Cases: To file' });
    const cell = await within(table).findByRole('rowheader', { name: '26-004101' });
    const row = cell.closest('[role="row"]') as HTMLElement;
    const [, toFile, custody] = within(row).getAllByRole('gridcell');
    expect(toFile?.textContent).toMatch(/To file$/);
    expect(custody?.textContent).toMatch(/—$/);
    expect(screen.getByRole('tab', { name: tabName('To file 1') })).toBeInTheDocument();
  });

  it('shows the custody of an unfiled arrest, past the deadline in words', async () => {
    theCounts = counts({ toFile: 1, toFileInCustodyOverdue: 1, inCustodyFilingDays: 2 });
    rows = [caseRow({ filingDraftCount: 1, daysInCustodyUnfiled: 3, isInCustodyFilingOverdue: true })];
    mount({ queue: 'filing' });
    expect(await screen.findByText('In custody 3 days')).toBeInTheDocument();
    expect(screen.getByText('Past the deadline of 2 days from the arrest')).toBeInTheDocument();
    expect(screen.getByText('Draft filing')).toBeInTheDocument();
  });

  it('marks unassigned cases and overdue ones in words in the default columns', async () => {
    rows = [caseRow({ isOverdue: true, hasOverdueTask: true })];
    mount({ queue: 'unassigned' });
    const table = await screen.findByRole('grid', { name: 'Cases: Unassigned' });
    expect(await within(table).findByText('Overdue')).toBeInTheDocument();
    const row = within(table)
      .getByRole('rowheader', { name: /26-004101/ })
      .closest('[role="row"]') as HTMLElement;
    const investigator = within(row).getAllByRole('gridcell')[2];
    expect(investigator?.textContent).toMatch(/Unassigned$/);
  });

  it('shows the caseload to a supervisor only', async () => {
    permissions = supervisor;
    const { unmount } = mount({ queue: 'open' });
    expect(await screen.findByRole('heading', { name: 'Open caseload' })).toBeInTheDocument();
    expect(await screen.findByText('Dana Whitfield')).toBeInTheDocument();
    unmount();
    permissions = ['case.read'];
    mount({ queue: 'open' });
    await screen.findByRole('tab', { name: tabName('All open 0') });
    expect(screen.queryByRole('heading', { name: 'Open caseload' })).not.toBeInTheDocument();
  });
});
