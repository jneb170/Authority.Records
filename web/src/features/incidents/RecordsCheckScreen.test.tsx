// Records' list of approved reports to check (post-MVP item 14): its two tabs with their counts, the rows as the server
// lists them, the three filters in the address, and the row as one link to its report. The reads are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { RecordsCheckSearch } from './recordsCheckSearch';
import { toListParams } from './recordsCheckSearch';
import type { RecordsCheckList, RecordsCheckListItem, RecordsCheckListParams } from './review/recordsCheckApi';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({ useNavigate: () => navigate }));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', recordsReviewOn: true },
    error: null,
  }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['incident.read', 'incident.records-check', 'config.read'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../cases/api', () => ({
  unitsQuery: { queryKey: ['units', 'active'], queryFn: () => Promise.resolve([{ id: unit, name: 'Patrol' }]) },
}));

const unit = '22222222-2222-2222-2222-222222222222';
const officer = '33333333-3333-3333-3333-333333333333';
let rows: RecordsCheckListItem[] = [];
const asked: RecordsCheckListParams[] = [];
vi.mock('./review/recordsCheckApi', async (original) => ({
  ...(await original<typeof import('./review/recordsCheckApi')>()),
  recordsCheckListQuery: (params: RecordsCheckListParams) => ({
    queryKey: ['incidents', 'records-check', 'list', params],
    queryFn: () => {
      asked.push(params);
      return Promise.resolve({
        items: rows,
        totalCount: rows.length,
        pageNumber: params.page,
        pageSize: params.size,
        on: true,
        toCheckCount: params.list === 'ToCheck' ? rows.length : 4,
        withOfficerCount: params.list === 'WithOfficer' ? rows.length : 2,
        officers: [{ userId: officer, name: 'Officer Diaz' }],
      } satisfies RecordsCheckList);
    },
  }),
}));

const { RecordsCheckScreen, dueText } = await import('./RecordsCheckScreen');

const item = (over: Partial<RecordsCheckListItem> = {}): RecordsCheckListItem => ({
  incidentId: '11111111-1111-1111-1111-111111111111',
  recordNumber: 10007,
  incidentNum: '26-004512',
  description: 'Burglary of a building',
  occurredOn: null,
  owningUnitId: unit,
  unitName: 'Patrol',
  officerUserId: officer,
  officerName: 'Officer Diaz',
  approvedAtUtc: '2027-01-02T15:00:00Z',
  dueReason: 'New',
  lastOutcome: null,
  lastAnswer: null,
  lastAnswerLabel: null,
  lastByUserId: null,
  lastByName: null,
  lastAtUtc: null,
  lastNote: null,
  cannotCheckReason: null,
  ...over,
});

function mount(search: RecordsCheckSearch = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RecordsCheckScreen search={search} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  navigate.mockClear();
  asked.length = 0;
  rows = [];
});

/** What a navigation would put in the address, from an empty one. */
const searched = () => {
  const change = navigate.mock.lastCall?.[0] as { search: (prev: RecordsCheckSearch) => RecordsCheckSearch };
  return JSON.parse(JSON.stringify(change.search({}))) as RecordsCheckSearch;
};

describe('the address', () => {
  it('asks for the reports to check, 50 a page, unless it says otherwise', () => {
    expect(toListParams({})).toEqual({
      list: 'ToCheck',
      unitId: undefined,
      officerUserId: undefined,
      approvedDaysAgo: undefined,
      page: 1,
      size: 50,
    });
    expect(toListParams({ list: 'with-officer', unit, officer, age: 7, page: 2, size: 25 })).toEqual({
      list: 'WithOfficer',
      unitId: unit,
      officerUserId: officer,
      approvedDaysAgo: 7,
      page: 2,
      size: 25,
    });
  });
});

describe('Records’ list', () => {
  it('lists each report with why it is here, its officer, unit and approval, and passes axe', async () => {
    rows = [
      item(),
      item({
        incidentId: '11111111-1111-1111-1111-111111111112',
        incidentNum: '26-004530',
        dueReason: 'Answered',
        lastAnswerLabel: 'Fixed',
        lastNote: 'Corrected in a supplement.',
      }),
      item({
        incidentId: '11111111-1111-1111-1111-111111111113',
        incidentNum: '',
        recordNumber: 10020,
        dueReason: 'Changed',
        cannotCheckReason: 'You approved this report, so somebody else checks it for Records.',
      }),
    ];
    const { container } = mount();
    const first = await screen.findByRole('row', { name: /26-004512/ });
    expect(within(first).getByText('New')).toBeInTheDocument();
    expect(within(first).getByText('Officer Diaz')).toBeInTheDocument();
    expect(within(first).getByText('Patrol')).toBeInTheDocument();
    expect(within(first).getByText('Jan 2, 2027, 09:00 CST')).toBeInTheDocument();
    expect(screen.getByText('Officer answered: Fixed')).toBeInTheDocument();
    expect(screen.getByText('Corrected in a supplement.')).toBeInTheDocument();
    expect(screen.getByText('#10020')).toBeInTheDocument();
    expect(screen.getByText('You approved this report, so somebody else checks it for Records.')).toBeInTheDocument();
    expect(screen.getByText('3 reports to check')).toBeInTheDocument();
    expect(first).toHaveAttribute('data-href', '/app/incidents/11111111-1111-1111-1111-111111111111');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says in the list’s words why a report is here', () => {
    expect(dueText(item())).toBe('New');
    expect(dueText(item({ dueReason: 'Changed' }))).toBe('Changed since Records last looked');
    expect(dueText(item({ dueReason: 'Answered', lastAnswerLabel: 'Nothing to change' }))).toBe(
      'Officer answered: Nothing to change',
    );
  });

  it('shows both lists’ counts, and opens the other from its first page', async () => {
    rows = [item()];
    mount({ page: 3 });
    await screen.findByRole('row', { name: /26-004512/ });
    const withOfficer = screen.getByRole('tab', { name: /With the officer/ });
    expect(withOfficer).toHaveTextContent('2');
    expect(screen.getByRole('tab', { name: /To check/ })).toHaveTextContent('1');
    await userEvent.click(withOfficer);
    expect(searched()).toEqual({ list: 'with-officer' });
  });

  it('shows a report with its officer with when it was sent back, by whom, and the note', async () => {
    rows = [
      item({
        dueReason: null,
        lastOutcome: 'SentBack',
        lastByName: 'Rita Records',
        lastAtUtc: '2027-01-03T18:00:00Z',
        lastNote: 'The victim’s date of birth is missing.',
      }),
    ];
    mount({ list: 'with-officer' });
    expect(await screen.findByText('Jan 3, 2027 by Rita Records')).toBeInTheDocument();
    expect(screen.getByText('The victim’s date of birth is missing.')).toBeInTheDocument();
    expect(asked.at(-1)?.list).toBe('WithOfficer');
    expect(screen.getByText('1 report with the officer')).toBeInTheDocument();
  });

  it('narrows by officer from the officers the server names, back on the first page', async () => {
    rows = [item()];
    mount({ page: 2 });
    await screen.findByRole('row', { name: /26-004512/ });
    await userEvent.click(screen.getByRole('button', { name: /Officer/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Officer Diaz' }));
    expect(searched()).toEqual({ officer });
  });

  it('says an empty list plainly, and says so differently under a filter', async () => {
    mount();
    expect(await screen.findByText('Nothing waits for Records to check.')).toBeInTheDocument();
    mount({ age: 30 });
    expect(await screen.findByText('No report matches these filters.')).toBeInTheDocument();
    expect(asked.at(-1)?.approvedDaysAgo).toBe(30);
  });
});
