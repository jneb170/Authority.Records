// The NIBRS submissions list with the router and the API replaced: the months from the start month to the agency's
// current one, newest first, each with its submissions, status and counts; the month past due marked for a holder of
// nibrs.submit only, as the server names it; "Prepare" with the month's counts and the zero report choice, and the
// request it sends; no start month set; a refusal shown as the server words it; axe.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { NibrsDueCounts, NibrsSubmissionSummary, PrepareNibrsSubmissionBody } from './api';

const navigate = vi.fn();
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

let due: Omit<NibrsDueCounts, 'year' | 'month'>;
let submissions: NibrsSubmissionSummary[] = [];
let listFailure: unknown;
let total: number | undefined;
const prepare = vi.fn<(body: PrepareNibrsSubmissionBody) => Promise<{ id: string }>>();
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  nibrsDueQuery: (year: number, month: number) => ({
    queryKey: ['nibrs', 'due', year, month],
    queryFn: () => Promise.resolve({ year, month, ...due }),
  }),
  nibrsSubmissionsQuery: (page: number, size: number) => ({
    queryKey: ['nibrs', 'submissions', 'list', page, size],
    queryFn: () =>
      listFailure
        ? Promise.reject(listFailure)
        : Promise.resolve({
            items: submissions,
            pageNumber: page,
            pageSize: size,
            totalCount: total ?? submissions.length,
          }),
  }),
  prepareNibrsSubmission: (body: PrepareNibrsSubmissionBody) => prepare(body),
}));

const { NibrsSubmissionsScreen } = await import('./NibrsSubmissionsScreen');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NibrsSubmissionsScreen page={1} size={50} />
    </QueryClientProvider>,
  );
}

const summary = (over: Partial<NibrsSubmissionSummary> = {}): NibrsSubmissionSummary => ({
  id: 's-1',
  reportingYear: 2026,
  reportingMonth: 10,
  sequence: 1,
  status: 'Sent',
  format: 'TexasDpsFlatFile',
  zeroReportRequested: false,
  preparedAtUtc: '2026-11-03T15:00:00',
  sentOn: '2026-11-04',
  newReportCount: 14,
  replacementCount: 2,
  deleteCount: 0,
  heldCount: 1,
  acceptedCount: 10,
  acceptedWithWarningsCount: 1,
  rejectedCount: 2,
  pendingCount: 3,
  ...over,
});

const months = () =>
  within(screen.getByRole('list', { name: 'Months' }))
    .getAllByRole('heading', { level: 2 })
    .map((h) => h.textContent);

beforeEach(() => {
  permissions = ['nibrs.report', 'nibrs.submit'];
  listFailure = undefined;
  total = undefined;
  prepare.mockReset();
  navigate.mockClear();
  // Fixed months: the server names the agency's current month, so the list never depends on today's date.
  due = {
    startMonth: '2026-08',
    newGroupA: 3,
    newGroupB: 1,
    changed: 2,
    deletionNeeded: 0,
    beforeStartMonth: 4,
    currentMonth: '2026-11',
    dueOn: '2026-12-15',
    pastDueMonths: ['2026-09', '2026-08'],
  };
  submissions = [
    summary({ sequence: 4 }),
    summary({ id: 's-2', reportingMonth: 9, sequence: 3, status: 'Prepared', sentOn: null }),
    summary({ id: 's-3', reportingMonth: 9, sequence: 2, status: 'Withdrawn', sentOn: '2026-10-05' }),
  ];
});

describe('the NIBRS submissions list', () => {
  it('lists the months from the start month, newest first, each with its submissions, and passes axe', async () => {
    const { container } = mount();
    await screen.findByRole('list', { name: 'Months' });
    expect(months()).toEqual(['November 2026', 'October 2026', 'September 2026', 'August 2026']);
    const october = screen.getByRole('heading', { name: 'October 2026' }).closest('li') as HTMLElement;
    expect(within(october).getByText('Submission 4')).toBeInTheDocument();
    expect(within(october).getByText('Sent', { selector: 'span' })).toBeInTheDocument();
    expect(
      within(october).getByText(
        '14 new, 2 replacements, 0 deletes, 1 held, 11 accepted, 2 rejected, 3 awaiting the state',
      ),
    ).toBeInTheDocument();
    const november = screen.getByRole('heading', { name: 'November 2026' }).closest('li') as HTMLElement;
    expect(within(november).getByText('No submission.')).toBeInTheDocument();
    expect(within(november).getByText('Current month')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('marks the months past due, as the server names them, to a holder of nibrs.submit', async () => {
    mount();
    await screen.findByRole('list', { name: 'Months' });
    const pastDue = screen.getAllByText('Past due').map((b) => b.closest('li')?.querySelector('h2')?.textContent);
    expect(pastDue).toEqual(['September 2026', 'August 2026']);
    expect(screen.getByText('From August 2026, 2 past due')).toBeInTheDocument();
  });

  it('marks nothing past due and offers no Prepare to a reader without nibrs.submit', async () => {
    permissions = ['nibrs.report'];
    mount();
    await screen.findByRole('list', { name: 'Months' });
    expect(screen.queryByText('Past due')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Prepare/ })).not.toBeInTheDocument();
  });

  it('prepares a month: its counts, the zero report choice, then its page', async () => {
    prepare.mockResolvedValue({ id: 'new-1' });
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Prepare November 2026' }));
    const dialog = await screen.findByRole('dialog', { name: 'Prepare November 2026' });
    expect(await within(dialog).findByText('New incident reports (Group A)')).toBeInTheDocument();
    expect(within(dialog).getByText(/Due by/)).toHaveTextContent(/Due by Dec 15, 2026\.$/);
    expect((await axe(dialog)).violations).toEqual([]);
    await user.click(within(dialog).getByRole('checkbox', { name: /Send a zero report/ }));
    await user.click(within(dialog).getByRole('button', { name: 'Prepare' }));
    await waitFor(() => expect(prepare).toHaveBeenCalledWith({ year: 2026, month: 11, zeroReport: true }));
    expect(navigate).toHaveBeenCalledWith({
      to: '/nibrs/submissions/$submissionId',
      params: { submissionId: 'new-1' },
      search: {},
    });
  });

  it('shows a refusal to prepare as the server words it, and stays open', async () => {
    prepare.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'nibrs.submission.unsent-file-downloaded',
        title: 'Refused',
        detail: 'A prepared file was downloaded and never recorded as sent.',
      }),
    );
    const user = userEvent.setup();
    mount();
    await user.click(await screen.findByRole('button', { name: 'Prepare October 2026' }));
    const dialog = await screen.findByRole('dialog', { name: 'Prepare October 2026' });
    await user.click(within(dialog).getByRole('button', { name: 'Prepare' }));
    expect(
      await within(dialog).findByText('A prepared file was downloaded and never recorded as sent.'),
    ).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
  });

  it('says the first NIBRS month is not set, and lists no month to prepare', async () => {
    due = { ...due, startMonth: null, pastDueMonths: [] };
    submissions = [];
    mount();
    expect(await screen.findByText('No first NIBRS month')).toBeInTheDocument();
    expect(screen.getByText('No submissions yet.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Prepare/ })).not.toBeInTheDocument();
  });

  it('shows a refusal to list as the server words it', async () => {
    listFailure = new ApiProblem(403, { status: 403, code: 'forbidden', title: 'Forbidden', detail: 'You may not.' });
    mount();
    expect(await screen.findByText('You may not.')).toBeInTheDocument();
  });

  it('never says a month has no submission while some submissions are on another page', async () => {
    // A page of one, the newest by number: October's. The others may be of any month, since the list is by number.
    submissions = [summary()];
    total = 3;
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <NibrsSubmissionsScreen page={1} size={1} />
      </QueryClientProvider>,
    );
    await screen.findByRole('list', { name: 'Months' });
    const text = (month: string) =>
      (screen.getByRole('heading', { name: month }).closest('li') as HTMLElement).textContent;
    for (const month of ['November 2026', 'September 2026', 'August 2026']) {
      expect(text(month)).toContain('None on this page of submissions.');
      expect(text(month)).not.toContain('No submission.');
    }
  });
});
