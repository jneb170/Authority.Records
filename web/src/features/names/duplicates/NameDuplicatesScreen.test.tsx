// The possible duplicate queue (classic retirement B9) with the router, the session and the API replaced: each pair with
// both names, strength, evidence and when it was found and reviewed; Compare and merge for an open pair of two names
// still there; Not the same and Put back on the queue, said and read again; Scan now; the last scan's counts only when
// the server gives them; the tabs and pages in the URL; names linked only for a reader of names.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { DuplicatePage, DuplicatePair, DuplicateStatus } from './duplicatesApi';
import type { DuplicatesView } from './duplicatesSearch';

type Nav = { search: Record<string, unknown>; replace?: boolean };
const navigate = vi.fn<(nav: Nav) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    search,
    ...rest
  }: {
    children: ReactNode;
    to: string;
    search?: { first?: number; second?: number };
    'aria-label'?: string;
    className?: string;
  }) => (
    <a href={`/app${to}?first=${search?.first}&second=${search?.second}`} aria-label={rest['aria-label']}>
      {children}
    </a>
  ),
  useNavigate: () => navigate,
}));
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
let permissions: string[] = [];
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve(Object.fromEntries(ids.map((id) => [id, 'D. Reyes']))),
    enabled: ids.length > 0,
  }),
}));

let current: DuplicatePage;
let failure: unknown;
const asked: [DuplicateStatus, number][] = [];
const dismiss = vi.fn<(id: string) => Promise<void>>();
const reopen = vi.fn<(id: string) => Promise<void>>();
const scan = vi.fn<() => Promise<unknown>>();
vi.mock('./duplicatesApi', async (original) => ({
  ...(await original<typeof import('./duplicatesApi')>()),
  duplicatePageQuery: (status: DuplicateStatus, page: number) => ({
    queryKey: ['names', 'duplicates', status, page],
    queryFn: () => {
      asked.push([status, page]);
      return failure ? Promise.reject(failure) : Promise.resolve(current);
    },
  }),
  dismissDuplicate: (id: string) => dismiss(id),
  reopenDuplicate: (id: string) => reopen(id),
  scanDuplicates: () => scan(),
}));

const { NameDuplicatesScreen } = await import('./NameDuplicatesScreen');

const pair = (over: Partial<DuplicatePair> = {}): DuplicatePair => ({
  id: 'p1',
  status: 'Open',
  closedReason: null,
  score: 100,
  strength: 5,
  evidence: [
    { code: 'SID', strength: 5, points: 100, description: 'Same state identification number' },
    { code: 'ALIAS', strength: 1, points: 0, description: 'The name that matched is an alias' },
    { code: 'SEX_CONFLICT', strength: 0, points: -20, description: 'Sex differs' },
  ],
  first: {
    nameId: 'n1',
    recordNumber: 10001,
    nameType: 'Person',
    lastOrBusinessName: 'Carter',
    firstName: 'Marcus',
    middleName: null,
    dateOfBirth: '1990-04-12T00:00:00',
    isAvailable: true,
  },
  second: {
    nameId: 'n2',
    recordNumber: 10002,
    nameType: 'Person',
    lastOrBusinessName: 'Carter',
    firstName: 'Mark',
    middleName: null,
    dateOfBirth: null,
    isAvailable: true,
  },
  firstFoundAtUtc: '2026-12-01T15:00:00',
  lastFoundAtUtc: '2026-12-01T15:00:00',
  reviewedAtUtc: null,
  reviewedByUserId: null,
  ...over,
});

const pageOf = (items: DuplicatePair[], over: Partial<DuplicatePage> = {}): DuplicatePage => ({
  items,
  totalCount: items.length,
  openCount: items.filter((p) => p.status === 'Open').length,
  lastScanCompletedAtUtc: '2026-12-01T15:00:00',
  lastNamesScanned: 12,
  lastPairsFound: 1,
  lastPairsClosed: 0,
  lastScanCountsWithheld: false,
  ...over,
});

// A tab's name runs its label and count together ("To review1"): compared without spaces.
/** The pair card (list item) a heading is in. */
function itemOf(heading: HTMLElement): HTMLElement {
  const item = heading.closest('li');
  if (!item) throw new Error('The heading is not in a list item.');
  return item;
}

const tabName = (expected: string) => (name: string) => name.replace(/\s+/g, '') === expected.replace(/\s+/g, '');

function mount(view: Partial<DuplicatesView> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NameDuplicatesScreen view={{ status: 'Open', page: 1, ...view }} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  permissions = ['name.read', 'name.merge', 'records.read'];
  current = pageOf([pair()]);
  failure = undefined;
  asked.length = 0;
  navigate.mockReset();
  dismiss.mockReset().mockResolvedValue(undefined);
  reopen.mockReset().mockResolvedValue(undefined);
  scan.mockReset();
});

describe('NameDuplicatesScreen', () => {
  it('shows each pair with both names, its strength, evidence and when it was found', async () => {
    const { container } = mount();
    const card = itemOf(await screen.findByRole('heading', { level: 2, name: 'No. 10001 and No. 10002' }));
    expect(within(card).getByText(/Definitive · score 100/)).toBeInTheDocument();
    expect(within(card).getByRole('link', { name: /Carter, Marcus/ })).toHaveAttribute(
      'href',
      '/app/names/by-number/10001',
    );
    expect(within(card).getByText('No. 10001 · Person · born 04/12/1990')).toBeInTheDocument();
    expect(within(card).getByText('No. 10002 · Person')).toBeInTheDocument();
    const evidence = within(card).getByRole('list', { name: 'Evidence for No. 10001 and No. 10002' });
    expect(evidence).toHaveTextContent('For: Same state identification number');
    expect(evidence).toHaveTextContent('Note: The name that matched is an alias');
    expect(evidence).toHaveTextContent('Against: Sex differs');
    expect(within(card).getByText(/^Found Dec 1, 2026, 09:00 CST$/)).toBeInTheDocument();
    expect(
      screen.getByText('Last scan Dec 1, 2026, 09:00 CST: 12 names checked, 1 pair added, 0 taken off.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: tabName('To review 1') })).toHaveAttribute('aria-selected', 'true');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('opens an open pair on the merge screen, but not a pair with a deleted name', async () => {
    current = pageOf([
      pair(),
      pair({
        id: 'p2',
        second: { ...pair().second, nameId: 'gone', recordNumber: null, isAvailable: false },
      }),
    ]);
    mount();
    const link = await screen.findByRole('link', { name: 'Compare and merge No. 10001 and No. 10002' });
    expect(link).toHaveAttribute('href', '/app/names/merge?first=10001&second=10002');
    const other = itemOf(screen.getByRole('heading', { name: 'No. 10001 and a deleted name' }));
    expect(within(other).getByText('A name that has since been deleted')).toBeInTheDocument();
    expect(within(other).queryByRole('link', { name: /Compare and merge/ })).toBeNull();
    // It can still be marked as not the same.
    expect(within(other).getByRole('button', { name: /^Not the same/ })).toBeInTheDocument();
  });

  it('marks a pair as not the same, says so where the focus goes, and reads the queue again', async () => {
    mount();
    const button = await screen.findByRole('button', { name: 'Not the same: No. 10001 and No. 10002' });
    const reads = asked.length;
    current = pageOf([]);
    await userEvent.click(button);
    expect(dismiss).toHaveBeenCalledWith('p1');
    const said = await screen.findByText('Marked as not the same. Later scans will leave this pair alone.');
    await waitFor(() => expect(said.closest('[tabindex="-1"]')).toHaveFocus());
    expect(asked.length).toBeGreaterThan(reads);
    expect(await screen.findByText('Nothing to review')).toBeInTheDocument();
  });

  it('puts a pair marked as not the same back on the queue, from its tab, with who reviewed it', async () => {
    current = pageOf([pair({ status: 'Dismissed', reviewedAtUtc: '2026-12-02T15:00:00', reviewedByUserId: 'u1' })], {
      openCount: 4,
    });
    mount({ status: 'Dismissed' });
    expect(await screen.findByText(/reviewed Dec 2, 2026, 09:00 CST by D\. Reyes/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Compare and merge/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /^Not the same/ })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Put back on the queue: No. 10001 and No. 10002' }));
    expect(reopen).toHaveBeenCalledWith('p1');
    expect(await screen.findByText('Put back on the queue.')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: tabName('To review 4') })).toBeInTheDocument();
    expect(asked[0]).toEqual(['Dismissed', 1]);
  });

  it('says a refused decision as the server words it, and keeps the pair', async () => {
    dismiss.mockRejectedValue(
      new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You do not have permission to do this.' }),
    );
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Not the same/ }));
    // A refusal is worded by its code (ProblemMessage), with the server's detail.
    expect(await screen.findByText('You do not have permission to do this.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 2, name: 'No. 10001 and No. 10002' })).toBeInTheDocument();
  });

  it('scans now and says what the scan did, or that one was running', async () => {
    scan.mockResolvedValueOnce({ namesScanned: 3, pairsFound: 1, pairsClosed: 0, alreadyRunning: false });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Scan now' }));
    expect(await screen.findByText('Scan finished: 3 names checked, 1 pair added, 0 taken off.')).toBeInTheDocument();
    scan.mockResolvedValueOnce({ namesScanned: 0, pairsFound: 0, pairsClosed: 0, alreadyRunning: true });
    await userEvent.click(screen.getByRole('button', { name: 'Scan now' }));
    expect(await screen.findByText('A scan is already running. Try again in a moment.')).toBeInTheDocument();
  });

  it('says only when the scan ran when its counts are withheld', async () => {
    current = pageOf([], { lastScanCountsWithheld: true, lastNamesScanned: 0, lastPairsFound: 0 });
    mount();
    expect(await screen.findByText('Last scan Dec 1, 2026, 09:00 CST.')).toBeInTheDocument();
    expect(screen.queryByText(/names checked/)).toBeNull();
  });

  it('puts the tab and the page in the URL', async () => {
    current = pageOf(
      Array.from({ length: 25 }, (_, i) => pair({ id: `p${i}` })),
      { totalCount: 30 },
    );
    mount();
    await screen.findAllByRole('heading', { level: 2 });
    expect(screen.getByText('1–25 of 30')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(navigate).toHaveBeenLastCalledWith({ search: { status: undefined, page: 2 }, replace: false });
    await userEvent.click(screen.getByRole('tab', { name: 'Merged' }));
    expect(navigate).toHaveBeenLastCalledWith({ search: { status: 'merged', page: undefined }, replace: false });
  });

  it('goes back to the last page when the page it showed emptied', async () => {
    current = pageOf([], { totalCount: 26 });
    mount({ page: 3 });
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({ search: { status: undefined, page: 2 }, replace: true }),
    );
  });

  it('names each name without a link for a reviewer who cannot read names, and no reviewer without records.read', async () => {
    permissions = ['name.merge'];
    current = pageOf([pair({ status: 'Dismissed', reviewedAtUtc: '2026-12-02T15:00:00', reviewedByUserId: 'u1' })]);
    mount({ status: 'Dismissed' });
    expect(await screen.findByText('Carter, Marcus')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Carter/ })).toBeNull();
    expect(screen.getByText(/reviewed Dec 2, 2026, 09:00 CST$/)).toBeInTheDocument();
  });

  it('says a refused read', async () => {
    failure = new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You do not have permission to do this.' });
    mount();
    expect(await screen.findByText('You do not have permission to do this.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 2 })).toBeNull();
  });
});
