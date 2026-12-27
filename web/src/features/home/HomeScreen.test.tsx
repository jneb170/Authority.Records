// The home page with the session, the settings and its reads replaced: what each role is shown, and that a record type
// the user cannot read is not shown at all, nor asked for.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

let permissions: string[] = [];
const asked: string[] = [];
let awaiting: unknown[] = [];
let returned: unknown[] = [];
let arrestsAwaiting: unknown[] = [];
// The arrest reports returned to the user (#499), counted apart from the reads above, which tests list exactly.
let arrestsReturned: unknown[] = [];
const askedArrestsReturned: string[] = [];
let reopenRequests: unknown[] = [];
// The supplements awaiting review (1.1 PR 6, on the classic home until classic retirement A1b), counted apart from the
// reads above, which tests list exactly.
let supplements: unknown[] = [];
let failSupplements = false;
const askedSupplements: string[] = [];
// The supplements the user still owes (post-MVP item 3, PR 2), counted apart from the reads above, which tests list exactly.
let toFinish: unknown[] = [];
let failToFinish = false;
const askedToFinish: string[] = [];
let failAwaiting = false;
let caseCounts: Record<string, number> = {};
let recentWork: { drafts: unknown[]; draftCount: number; recent: unknown[] } = {
  drafts: [],
  draftCount: 0,
  recent: [],
};
let failRecentWork = false;
// The pinned records (roadmap 5.5) are counted apart from the reads above, which tests list exactly.
let pinned: unknown[] = [];
// The user's open locks are likewise counted apart from the reads above.
let locks: unknown[] = [];
const askedLocks: string[] = [];
const askedPins: string[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    params,
    search,
    className,
  }: {
    children: ReactNode;
    to: string;
    params?: Record<string, string>;
    search?: object;
    className?: string;
  }) => (
    <a
      className={className}
      href={`/app${to.replace(/\$(\w+)/g, (_, k: string) => params?.[k] ?? '')}${search && Object.keys(search).length ? `?${new URLSearchParams(search as Record<string, string>)}` : ''}`}
    >
      {children}
    </a>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', displayName: 'Demo Visitor 4041', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
// Its own test: FeaturesScreen.test.tsx.
vi.mock('../features-page/FeaturesLink', () => ({ FeaturesLink: () => null }));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
const page = (items: unknown[]) => ({ items, totalCount: items.length, pageNumber: 1, pageSize: 10 });
vi.mock('./api', async (original) => {
  const actual = await original<typeof import('./api')>();
  return {
    ...actual,
    awaitingReviewQuery: {
      ...actual.awaitingReviewQuery,
      queryFn: () => {
        asked.push('awaiting');
        return failAwaiting ? Promise.reject(new Error('down')) : Promise.resolve(page(awaiting));
      },
    },
    awaitingSupplementReviewQuery: {
      ...actual.awaitingSupplementReviewQuery,
      queryFn: () => {
        askedSupplements.push('supplements-awaiting');
        return failSupplements ? Promise.reject(new Error('down')) : Promise.resolve(page(supplements));
      },
    },
    supplementsToFinishQuery: {
      ...actual.supplementsToFinishQuery,
      queryFn: () => {
        askedToFinish.push('supplements-to-finish');
        return failToFinish ? Promise.reject(new Error('down')) : Promise.resolve(page(toFinish));
      },
    },
    returnedToMeQuery: {
      ...actual.returnedToMeQuery,
      queryFn: () => {
        asked.push('returned');
        return Promise.resolve(page(returned));
      },
    },
    awaitingArrestReviewQuery: {
      ...actual.awaitingArrestReviewQuery,
      queryFn: () => {
        asked.push('arrests-awaiting');
        return Promise.resolve(page(arrestsAwaiting));
      },
    },
    arrestsReturnedToMeQuery: {
      ...actual.arrestsReturnedToMeQuery,
      queryFn: () => {
        askedArrestsReturned.push('arrests-returned');
        return Promise.resolve(page(arrestsReturned));
      },
    },
    awaitingReopenRequestsQuery: {
      ...actual.awaitingReopenRequestsQuery,
      queryFn: () => {
        asked.push('reopen-requests');
        return Promise.resolve(page(reopenRequests));
      },
    },
    myLocksQuery: {
      ...actual.myLocksQuery,
      queryFn: () => {
        askedLocks.push('locks');
        return Promise.resolve({ locks });
      },
    },
    myRecentWorkQuery: {
      ...actual.myRecentWorkQuery,
      queryFn: () => {
        asked.push('recent-work');
        return failRecentWork ? Promise.reject(new Error('down')) : Promise.resolve(recentWork);
      },
    },
  };
});

vi.mock('../pins/api', async (original) => {
  const actual = await original<typeof import('../pins/api')>();
  return {
    ...actual,
    myPinsQuery: {
      ...actual.myPinsQuery,
      queryFn: () => {
        askedPins.push('pins');
        return Promise.resolve({ items: pinned });
      },
    },
  };
});

vi.mock('../cases/api', async (original) => {
  const actual = await original<typeof import('../cases/api')>();
  return {
    ...actual,
    caseCountsQuery: {
      ...actual.caseCountsQuery,
      queryFn: () => {
        asked.push('case-counts');
        return Promise.resolve(counts(caseCounts));
      },
    },
    myTasksQuery: {
      ...actual.myTasksQuery,
      queryFn: () => {
        asked.push('my-tasks');
        return Promise.resolve([]);
      },
    },
  };
});

const { counts } = await import('../cases/fixtures');
const { HomeScreen } = await import('./HomeScreen');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <HomeScreen />
    </QueryClientProvider>,
  );
}

const report = (n: number, extra: object = {}) => ({
  reviewId: `r${n}`,
  incidentId: `i${n}`,
  recordNumber: 10000 + n,
  incidentNum: `26-00000${n}`,
  description: 'Theft',
  submittedByName: 'D. Reyes',
  submittedAtUtc: '2026-11-27T15:00:00Z',
  nibrsErrorCount: 0,
  ...extra,
});

const everything = [
  'records.read',
  'incident.read',
  'incident.write',
  'incident.approve',
  'arrest.read',
  'arrest.write',
  'citation.read',
  'citation.write',
  'name.read',
  'name.write',
];

beforeEach(() => {
  permissions = [...everything];
  asked.length = 0;
  awaiting = [];
  returned = [];
  arrestsAwaiting = [];
  arrestsReturned = [];
  askedArrestsReturned.length = 0;
  reopenRequests = [];
  supplements = [];
  failSupplements = false;
  askedSupplements.length = 0;
  toFinish = [];
  failToFinish = false;
  askedToFinish.length = 0;
  failAwaiting = false;
  caseCounts = {};
  recentWork = { drafts: [], draftCount: 0, recent: [] };
  failRecentWork = false;
  pinned = [];
  askedPins.length = 0;
  locks = [];
  askedLocks.length = 0;
});

describe('the home page', () => {
  describe('pinned records (roadmap 5.5)', () => {
    const pin = (recordType: string, recordId: string, identifier: string, status: string | null = null) => ({
      recordType,
      recordId,
      recordNumber: 7,
      identifier,
      status,
      pinnedAtUtc: '2026-12-06T10:00:00Z',
    });

    it('lists the pins as links to their pages and passes axe', async () => {
      pinned = [
        pin('Incident', 'i1', '26-000123', 'Open'),
        pin('Warrant', 'w1', 'CPF-1'),
        pin('PropertyItem', 'p1', 'Computer #7'),
        pin('Vehicle', 'v1', '2003 Accord #4'),
      ];
      const { container } = mount();
      const section = (await screen.findByRole('heading', { name: 'Pinned records' })).closest(
        'section',
      ) as HTMLElement;
      expect(within(section).getByRole('link', { name: '26-000123' })).toHaveAttribute('href', '/app/incidents/i1');
      expect(within(section).getByRole('link', { name: 'CPF-1' })).toHaveAttribute('href', '/app/warrants/w1');
      expect(within(section).getByRole('link', { name: 'Computer #7' })).toHaveAttribute('href', '/app/property/p1');
      expect(within(section).getByRole('link', { name: '2003 Accord #4' })).toHaveAttribute('href', '/app/vehicles/v1');
      expect(within(section).getByText('Open')).toBeInTheDocument();
      expect((await axe(container)).violations).toEqual([]);
    });

    it('says only that nothing is pinned when the server lists nothing, whatever the reason', async () => {
      mount();
      expect(await screen.findByText(/Nothing pinned/)).toBeInTheDocument();
    });

    it('is neither shown nor asked for by a role without records.read', async () => {
      permissions = ['name.read'];
      mount();
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('heading', { name: 'Pinned records' })).toBeNull();
      expect(askedPins).toEqual([]);
    });
  });

  describe('my open locks (roadmap 2.2)', () => {
    const lock = (recordType: string, recordId: string, identifier: string) => ({
      recordType,
      recordId,
      recordNumber: 7,
      identifier,
      description: null,
      status: 'Open',
      lockedAtUtc: '2026-11-27T15:00:00',
      expiresAtUtc: '2026-11-27T15:30:00',
    });

    it('lists each lock with the record to open and when it was taken, and passes axe', async () => {
      locks = [lock('Incident', 'i1', '26-000001'), lock('Name', 'n1', 'Rivera, Ana')];
      const { container } = mount();
      const list = await screen.findByRole('list', { name: 'My open locks' });
      expect(within(list).getByRole('link', { name: '26-000001' })).toHaveAttribute('href', '/app/incidents/i1');
      expect(within(list).getByRole('link', { name: 'Rivera, Ana' })).toHaveAttribute('href', '/app/names/n1');
      expect(
        within(list).getAllByText(/Last active Nov 27, 2026, 09:00 CST, lapses Nov 27, 2026, 09:30 CST/),
      ).toHaveLength(2);
      expect(within(list).getByRole('button', { name: 'Release lock on Incident 26-000001' })).toBeInTheDocument();
      expect((await axe(container)).violations).toEqual([]);
    });

    it('says so when the user holds no lock', async () => {
      mount();
      expect(await screen.findByText(/No open locks/)).toBeInTheDocument();
    });

    it('is neither shown nor asked for by a role without records.read', async () => {
      permissions = ['name.read'];
      mount();
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('heading', { name: 'My open locks' })).toBeNull();
      expect(askedLocks).toEqual([]);
    });
  });

  it('welcomes the user, offers a tile for each area and the queues, reads no record list, and passes axe', async () => {
    awaiting = [report(1)];
    const { container } = mount();
    expect(screen.getByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(screen.getByText('Demo Visitor 4041')).toBeInTheDocument();
    for (const area of ['Incidents', 'Arrests', 'Citations', 'Names'])
      expect(screen.getByRole('heading', { level: 3, name: area })).toBeInTheDocument();
    // All of them, whatever filter the user's own list starts with (roadmap 3.11 PR 9b).
    for (const area of ['incidents', 'arrests', 'citations'])
      expect(screen.getByRole('link', { name: `View all ${area}` })).toHaveAttribute(
        'href',
        `/app/${area}?everything=true`,
      );
    expect(screen.getByRole('link', { name: 'New citation' })).toHaveAttribute('href', '/app/citations/new');
    expect(screen.getByRole('link', { name: 'New arrest' })).toHaveAttribute('href', '/app/arrests/new');
    expect(await screen.findByRole('heading', { name: 'Reports needing you' })).toBeInTheDocument();
    // Only the queues and the user's own work are read: no record list, whose read is audited as naming the records
    // on its page.
    await screen.findByRole('heading', { name: 'My recent work' });
    expect([...new Set(asked)].sort()).toEqual(['awaiting', 'recent-work', 'returned']);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows no tile, count or queue for a record type the user cannot read, and asks for none', async () => {
    permissions = ['records.read', 'name.read'];
    mount();
    expect(screen.getByRole('heading', { level: 3, name: 'Names' })).toBeInTheDocument();
    for (const area of ['Incidents', 'Arrests', 'Citations'])
      expect(screen.queryByRole('heading', { level: 3, name: area })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Reports needing you' })).toBeNull();
    // Without write, no New.
    expect(screen.queryByRole('link', { name: 'New name' })).toBeNull();
    await new Promise((r) => setTimeout(r, 0));
    // Only the user's own work, which the server limits to the names they may read.
    expect(asked).toEqual(['recent-work']);
  });

  it('offers New only where the user may write', () => {
    permissions = ['records.read', 'incident.read', 'arrest.read', 'arrest.write'];
    mount();
    expect(screen.queryByRole('link', { name: 'New incident' })).toBeNull();
    expect(screen.getByRole('link', { name: 'New arrest' })).toBeInTheDocument();
  });

  it('lists the reports awaiting review and those returned, each only for a role its route admits', async () => {
    awaiting = [report(1), report(2, { nibrsErrorCount: 2 })];
    returned = [
      report(3, {
        returnComments: 'Add the victim',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      }),
    ];
    mount();
    const awaitingTable = await screen.findByRole('grid', { name: 'Reports awaiting my review' });
    expect(within(awaitingTable).getByText('26-000001')).toBeInTheDocument();
    expect(within(awaitingTable).getByText('2 errors')).toBeInTheDocument();
    const returnedTable = screen.getByRole('grid', { name: 'Reports returned to me' });
    expect(within(returnedTable).getByText('Add the victim')).toBeInTheDocument();
    expect(within(returnedTable).getByText('Sgt. Ortiz')).toBeInTheDocument();

    // In the agency's zone: 15:00 UTC is 09:00 in Chicago.
    expect(within(awaitingTable).getAllByText(/09:00/).length).toBeGreaterThan(0);
  });

  it('lists the arrest reports awaiting review only for a holder of arrest.approve (1.1 PR 7)', async () => {
    arrestsAwaiting = [
      {
        reviewId: 'ar1',
        arrestId: 'a1',
        recordNumber: 20001,
        arrestNum: 'AR-2026-000001',
        submittedByName: 'D. Reyes',
        submittedAtUtc: '2026-11-27T15:00:00Z',
      },
    ];
    mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(asked).not.toContain('arrests-awaiting');
    expect(screen.queryByRole('grid', { name: 'Arrest reports awaiting my review' })).not.toBeInTheDocument();
  });

  it('shows the arrest queue to a reviewer of arrests who does not read incidents, and asks for no incident queue', async () => {
    permissions = ['records.read', 'arrest.read', 'arrest.approve'];
    arrestsAwaiting = [
      {
        reviewId: 'ar1',
        arrestId: 'a1',
        recordNumber: 20001,
        arrestNum: 'AR-2026-000001',
        submittedByName: 'D. Reyes',
        submittedAtUtc: '2026-11-27T15:00:00Z',
      },
    ];
    mount();
    expect(await screen.findByRole('grid', { name: 'Arrest reports awaiting my review' })).toBeInTheDocument();
    expect(asked).not.toContain('awaiting');
    expect(asked).not.toContain('returned');
  });

  it('shows the arrest reports awaiting a reviewer who may approve them, each linked to its arrest', async () => {
    permissions = [...everything, 'arrest.approve'];
    arrestsAwaiting = [
      {
        reviewId: 'ar1',
        arrestId: 'a1',
        recordNumber: 20001,
        arrestNum: 'AR-2026-000001',
        submittedByName: 'D. Reyes',
        submittedAtUtc: '2026-11-27T15:00:00Z',
      },
    ];
    mount();
    const table = await screen.findByRole('grid', { name: 'Arrest reports awaiting my review' });
    expect(within(table).getByText('AR-2026-000001')).toBeInTheDocument();
    expect(within(table).getByText('D. Reyes')).toBeInTheDocument();
  });

  it('lists the arrest reports returned to their author with what to fix, only for a holder of arrest.write (#499)', async () => {
    arrestsReturned = [
      {
        reviewId: 'ar2',
        arrestId: 'a2',
        recordNumber: 20002,
        arrestNum: 'AR-2026-000002',
        submittedByName: 'D. Reyes',
        submittedAtUtc: '2026-11-27T15:00:00Z',
        returnComments: 'Add the second charge.',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      },
    ];
    const { container } = mount();
    const table = await screen.findByRole('grid', { name: 'Arrest reports returned to me' });
    expect(within(table).getByText('AR-2026-000002')).toBeInTheDocument();
    expect(within(table).getByText('Add the second charge.')).toBeInTheDocument();
    expect(within(table).getByText('Sgt. Ortiz')).toBeInTheDocument();
    expect(table.querySelector('[data-href]')?.getAttribute('data-href')).toBe('/app/arrests/a2');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('lists the arrest reports returned to an author of arrests who does not read incidents (#499)', async () => {
    permissions = ['records.read', 'arrest.read', 'arrest.write'];
    arrestsReturned = [
      {
        reviewId: 'ar3',
        arrestId: 'a3',
        recordNumber: 20003,
        arrestNum: 'AR-2026-000003',
        submittedByName: 'D. Reyes',
        submittedAtUtc: '2026-11-27T15:00:00Z',
        returnComments: 'Add the custody time.',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      },
    ];
    mount();
    const table = await screen.findByRole('grid', { name: 'Arrest reports returned to me' });
    expect(within(table).getByText('Add the custody time.')).toBeInTheDocument();
  });

  it('does not ask a reader of arrests who may not write them for the arrest reports returned to them', async () => {
    permissions = ['records.read', 'arrest.read'];
    mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(askedArrestsReturned).toEqual([]);
    expect(screen.queryByRole('grid', { name: 'Arrest reports returned to me' })).toBeNull();
  });

  it('lists the requests to reopen a closed report only for a holder of incident.reopen (1.1 PR 8)', async () => {
    reopenRequests = [
      {
        requestId: 'q1',
        incidentId: 'i9',
        recordNumber: 10009,
        incidentNum: '26-000009',
        requestedByName: 'D. Reyes',
        requestedAtUtc: '2026-11-27T15:00:00Z',
        reason: 'The victim’s address is wrong.',
      },
    ];
    const first = mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(asked).not.toContain('reopen-requests');
    expect(screen.queryByRole('grid', { name: 'Requests to reopen a closed report' })).not.toBeInTheDocument();
    first.unmount();

    permissions = [...everything, 'incident.reopen'];
    mount();
    const table = await screen.findByRole('grid', { name: 'Requests to reopen a closed report' });
    expect(within(table).getByText('26-000009')).toBeInTheDocument();
    expect(within(table).getByText('The victim’s address is wrong.')).toBeInTheDocument();
    expect(within(table).getByText('D. Reyes')).toBeInTheDocument();
  });

  it('lists the supplements awaiting a reviewer, each opening its case, or the classic incident page, to decide it', async () => {
    supplements = [
      {
        incidentId: 'i7',
        recordNumber: 10007,
        incidentNum: '26-000007',
        narrativeId: 'n7',
        title: 'Follow-up interview',
        reviewId: 'sr7',
        submittedByUserId: 'u2',
        submittedByName: 'Det. Whitfield',
        submittedAtUtc: '2026-11-27T15:00:00Z',
        writtenByUserId: 'u2',
        writtenByName: 'Det. Whitfield',
      },
    ];
    permissions = [...everything, 'case.read'];
    const { unmount } = mount();
    const table = await screen.findByRole('grid', { name: 'Supplements awaiting my review' });
    expect(within(table).getByText('Follow-up interview')).toBeInTheDocument();
    expect(within(table).getByText('26-000007')).toBeInTheDocument();
    expect(within(table).getByText('Det. Whitfield')).toBeInTheDocument();
    expect(within(table).getAllByText(/09:00/).length).toBeGreaterThan(0);
    const row = within(table)
      .getAllByRole('row')
      .find((r) => r.getAttribute('data-href'));
    // Decided on the incident, whose narratives carry the supplement's review, for a case reader too: a supplement written
    // on the incident (post-MVP item 3) may be on a report with no case.
    expect(row).toHaveAttribute('data-href', '/app/incidents/i7');
    unmount();

    // And for a reviewer who cannot read cases.
    permissions = [...everything];
    mount();
    const plain = await screen.findByRole('grid', { name: 'Supplements awaiting my review' });
    const plainRow = within(plain)
      .getAllByRole('row')
      .find((r) => r.getAttribute('data-href'));
    expect(plainRow).toHaveAttribute('data-href', '/app/incidents/i7');
  });

  it('does not ask for the supplements awaiting review without incident.approve, and says so when they cannot be read', async () => {
    permissions = ['records.read', 'incident.read', 'incident.write'];
    mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(askedSupplements).toEqual([]);

    permissions = [...everything];
    failSupplements = true;
    mount();
    expect(await screen.findByText(/Could not load the review queues/)).toBeInTheDocument();
    expect(askedSupplements).toEqual(['supplements-awaiting']);
  });

  it('lists the supplements the user still owes, where each stands and what to fix, each opening its report', async () => {
    toFinish = [
      {
        incidentId: 'i8',
        recordNumber: 10008,
        incidentNum: '26-000008',
        narrativeId: 'n8',
        title: 'Backup officer statement',
        reviewStatus: 'NotSubmitted',
        reviewStatusLabel: 'Not submitted',
        writtenAtUtc: '2026-11-27T15:00:00Z',
        sinceUtc: '2026-11-27T15:00:00Z',
        returnedByName: null,
        returnComments: null,
      },
      {
        incidentId: 'i9',
        recordNumber: 10009,
        incidentNum: '',
        narrativeId: 'n9',
        title: 'Lab result',
        reviewStatus: 'Returned',
        reviewStatusLabel: 'Returned',
        writtenAtUtc: '2026-11-26T15:00:00Z',
        sinceUtc: '2026-11-27T18:30:00Z',
        returnedByName: 'Sgt. Ortiz',
        returnComments: 'Add the lab case number.',
      },
    ];
    permissions = [...everything, 'records.write'];
    const { container } = mount();
    const table = await screen.findByRole('grid', { name: 'My supplements to finish' });
    expect(screen.getByRole('heading', { level: 3, name: /My supplements to finish/ })).toHaveTextContent('2');
    expect(within(table).getByText('Backup officer statement')).toBeInTheDocument();
    expect(within(table).getByText('Not submitted')).toBeInTheDocument();
    // A report with no incident number is named by its record number.
    expect(within(table).getByText('#10009')).toBeInTheDocument();
    expect(within(table).getByText('Add the lab case number.')).toBeInTheDocument();
    expect(within(table).getAllByText(/12:30/).length).toBeGreaterThan(0);
    const rows = within(table)
      .getAllByRole('row')
      .filter((r) => r.getAttribute('data-href'));
    expect(rows.map((r) => r.getAttribute('data-href'))).toEqual(['/app/incidents/i8', '/app/incidents/i9']);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks for the supplements to finish only with records.write and incident.read, and says so when they cannot be read', async () => {
    // A writer of supplements need not write reports (a case's investigator): records.write is what submitting asks.
    permissions = ['records.read', 'incident.read', 'records.write'];
    const { unmount } = mount();
    await waitFor(() => expect(askedToFinish).toEqual(['supplements-to-finish']));
    unmount();

    askedToFinish.length = 0;
    permissions = [...everything];
    const second = mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    second.unmount();
    permissions = ['records.read', 'records.write', 'arrest.read', 'arrest.write'];
    mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(askedToFinish).toEqual([]);

    permissions = ['records.read', 'incident.read', 'records.write'];
    failToFinish = true;
    mount();
    expect(await screen.findByText(/Could not load the review queues/)).toBeInTheDocument();
  });

  it('does not ask an author who may not approve for the reports awaiting review', async () => {
    returned = [
      report(3, {
        returnComments: 'Add the victim',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      }),
    ];
    permissions = ['records.read', 'incident.read', 'incident.write'];
    mount();
    await screen.findByRole('grid', { name: 'Reports returned to me' });
    expect(asked.sort()).toEqual(['recent-work', 'returned']);
  });

  it('does not ask a reviewer who may not write for the reports returned to them', async () => {
    awaiting = [report(1)];
    permissions = ['records.read', 'incident.read', 'incident.approve'];
    mount();
    await screen.findByRole('grid', { name: 'Reports awaiting my review' });
    expect(asked.sort()).toEqual(['awaiting', 'recent-work']);
  });

  it('shows no review section when both queues are empty, and says so when one could not be read', async () => {
    mount();
    await new Promise((r) => setTimeout(r, 0));
    expect(asked.sort()).toEqual(['awaiting', 'recent-work', 'returned']);
    expect(screen.queryByRole('heading', { name: 'Reports needing you' })).toBeNull();
    failAwaiting = true;
    mount();
    expect(await screen.findByText(/Could not load the review queues/)).toBeInTheDocument();
  });

  it('drops the classic home sections: no counts, activity or map placeholder, and no link to the classic home', () => {
    mount();
    for (const title of ['Current records', 'Recent activity', 'Activity map'])
      expect(screen.queryByRole('heading', { name: title })).toBeNull();
    expect(screen.queryByRole('link', { name: /classic home page/ })).toBeNull();
  });

  describe('work waiting', () => {
    const withCases = [...everything, 'case.read', 'case.supervise'];

    it('shows each non-zero count as a link to its list, hides zeros, and lists the next tasks', async () => {
      permissions = withCases;
      caseCounts = { mine: 3, myTasks: 2, myOverdueTasks: 1, toScreen: 4, unassigned: 0, awaitingApproval: 0 };
      mount();
      const block = (await screen.findByRole('heading', { level: 2, name: 'Work waiting' })).closest('section');
      if (!block) throw new Error('No work-waiting section');
      const link = (name: RegExp) => within(block).getByRole('link', { name });
      expect(link(/My cases/)).toHaveAttribute('href', '/app/cases?queue=mine');
      expect(link(/My open tasks/)).toHaveAttribute('href', '/app/cases?queue=tasks');
      expect(link(/My overdue tasks/)).toHaveAttribute('href', '/app/cases?queue=tasks');
      expect(link(/To screen/)).toHaveAttribute('href', '/app/cases?queue=screening');
      expect(within(link(/My cases/)).getByText('3')).toBeInTheDocument();
      for (const zero of [/Unassigned/, /Awaiting approval/, /Overdue cases/, /To file/])
        expect(within(block).queryByRole('link', { name: zero })).toBeNull();
      // Never asked for the task rows: that route is audited as a list of up to 500 cases.
      expect(asked).not.toContain('my-tasks');
      expect(asked).toContain('case-counts');
    });

    it('shows a user without case.supervise only their own counts, not the agency queues', async () => {
      permissions = [...everything, 'case.read'];
      caseCounts = { mine: 2, toScreen: 4, unassigned: 7, awaitingApproval: 2, overdue: 3, stalled: 5, toFile: 1 };
      mount();
      const block = (await screen.findByRole('heading', { name: 'Work waiting' })).closest('section');
      if (!block) throw new Error('No work-waiting section');
      expect(within(block).getByRole('link', { name: /My cases/ })).toBeInTheDocument();
      for (const agency of [
        /To screen/,
        /Unassigned/,
        /Awaiting approval/,
        /Overdue cases/,
        /No recent activity/,
        /To file/,
      ])
        expect(within(block).queryByRole('link', { name: agency })).toBeNull();
    });

    it('shows nothing when every count is zero, and does not ask for tasks when there are none', async () => {
      permissions = withCases;
      mount();
      await waitFor(() => expect(asked).toContain('case-counts'));
      await new Promise((r) => setTimeout(r, 20));
      expect(screen.queryByRole('heading', { name: 'Work waiting' })).toBeNull();
      expect(asked).not.toContain('my-tasks');
    });

    it('never asks for the task rows, for any role', async () => {
      for (const extra of [[], ['case.supervise']]) {
        permissions = [...everything, 'case.read', ...extra];
        caseCounts = { myTasks: 8, myOverdueTasks: 2 };
        const { unmount } = mount();
        await screen.findByRole('heading', { name: 'Work waiting' });
        unmount();
      }
      expect(asked).toContain('case-counts');
      expect(asked).not.toContain('my-tasks');
    });

    it('is not shown, and nothing is asked, without case.read', async () => {
      caseCounts = { mine: 3 };
      mount();
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('heading', { name: 'Work waiting' })).toBeNull();
      expect(asked).not.toContain('case-counts');
      expect(asked).not.toContain('my-tasks');
    });

    it('is not shown, and nothing is asked, with case.read but not incident.read, which the server refuses', async () => {
      permissions = [...everything.filter((p) => p !== 'incident.read'), 'case.read', 'case.supervise'];
      caseCounts = { mine: 3 };
      mount();
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('heading', { name: 'Work waiting' })).toBeNull();
      expect(asked).not.toContain('case-counts');
      expect(asked).not.toContain('my-tasks');
    });
  });

  describe('my recent work', () => {
    const item = (recordType: string, recordId: string, extra: object = {}) => ({
      recordType,
      recordId,
      recordNumber: 100,
      identifier: `${recordType}-${recordId}`,
      description: null,
      status: 'Draft',
      review: null,
      activity: 'Created',
      activityAtUtc: '2026-11-27T15:00:00',
      ...extra,
    });
    const section = async () => {
      const heading = await screen.findByRole('heading', { level: 2, name: 'My recent work' });
      const block = heading.closest('section');
      if (!block) throw new Error('No my-recent-work section');
      return block;
    };

    it('lists my drafts and my other records, each row a link to its record, and passes axe', async () => {
      recentWork = {
        drafts: [
          item('Incident', 'inc-1', {
            identifier: '26-000123',
            review: 'Returned',
            activity: 'Submitted',
            description: 'Burglary',
          }),
          item('Arrest', 'arr-1', { identifier: 'A-26-0007' }),
          item('Citation', 'cit-1', { identifier: '#88', description: 'Speeding' }),
        ],
        draftCount: 3,
        recent: [
          item('Incident', 'inc-2', { identifier: '26-000099', status: 'Open', activity: 'Changed' }),
          item('Name', 'nam-1', { identifier: 'Reyes, Ana', status: null }),
        ],
      };
      const { container } = mount();
      const block = await section();

      const drafts = within(block).getByRole('grid', { name: 'My drafts' });
      const [first, second] = within(drafts).getAllByRole('row').slice(1);
      const rows = within(drafts).getAllByRole('row').slice(1);
      if (!first || !second) throw new Error('Expected two draft rows');
      expect(rows.map((r) => r.getAttribute('data-href'))).toEqual([
        '/app/incidents/inc-1',
        '/app/arrests/arr-1',
        '/app/citations/cit-1',
      ]);
      expect(within(first).getByText('Returned for changes')).toBeInTheDocument();
      expect(within(first).getByText('Burglary')).toBeInTheDocument();
      // When the user did it, in the agency's zone: 15:00 UTC is 09:00 in Chicago.
      expect(within(first).getByText(/^Submitted .*09:00/)).toBeInTheDocument();
      expect(within(second).getByText('Arrest')).toBeInTheDocument();
      expect(within(block).getByText('3')).toBeInTheDocument();

      const recent = within(block).getByRole('grid', { name: 'Records I recently created or changed' });
      const recentRows = within(recent).getAllByRole('row').slice(1);
      const [changed, person] = recentRows;
      if (!changed || !person) throw new Error('Expected two recent rows');
      expect(recentRows.map((r) => r.getAttribute('data-href'))).toEqual(['/app/incidents/inc-2', '/app/names/nam-1']);
      expect(within(changed).getByText('Open')).toBeInTheDocument();
      expect(within(person).getByText('Reyes, Ana')).toBeInTheDocument();
      // Nothing in the block names a colleague: no "by" anyone.
      expect(within(block).queryByText(/\bby\b/)).toBeNull();
      expect((await axe(container)).violations).toEqual([]);
    });

    it('leaves out My drafts for a role that reads only names, which have none', async () => {
      permissions = ['records.read', 'name.read'];
      recentWork = {
        drafts: [],
        draftCount: 0,
        recent: [item('Name', 'nam-1', { identifier: 'Reyes, Ana', status: null })],
      };
      mount();
      const block = await section();
      expect(within(block).queryByRole('grid', { name: 'My drafts' })).toBeNull();
      expect(within(block).queryByRole('heading', { name: /My drafts/ })).toBeNull();
      const recent = within(block).getByRole('grid', { name: 'Records I recently created or changed' });
      expect(within(recent).getByText('Reyes, Ana')).toBeInTheDocument();
    });

    it('says a draft was started for me from a dispatch call, not that I made it', async () => {
      recentWork = { drafts: [item('Incident', 'inc-1', { activity: 'FromCall' })], draftCount: 1, recent: [] };
      mount();
      const drafts = within(await section()).getByRole('grid', { name: 'My drafts' });
      expect(within(drafts).getByText(/^Started from a dispatch call .*09:00/)).toBeInTheDocument();
    });

    it('says how many drafts there are when it shows only the last ten', async () => {
      recentWork = {
        drafts: Array.from({ length: 10 }, (_, n) => item('Incident', `inc-${n}`)),
        draftCount: 14,
        recent: [],
      };
      mount();
      const block = await section();
      expect(within(block).getByText('The first 10 of your 14 drafts.')).toBeInTheDocument();
      expect(within(block).getByText('No other records you created or changed.')).toBeInTheDocument();
    });

    it('says there is nothing yet, rather than showing anyone else’s records, when the user has no work', async () => {
      mount();
      const block = await section();
      expect(within(block).getByText(/^Nothing yet\./)).toBeInTheDocument();
      expect(within(block).queryByRole('grid')).toBeNull();
    });

    it('says so when it could not be read', async () => {
      failRecentWork = true;
      mount();
      expect(await screen.findByText(/Could not load your recent work/)).toBeInTheDocument();
    });

    it('is neither shown nor asked for by a role that reads none of incidents, arrests, citations and names', async () => {
      permissions = ['records.read', 'case.read'];
      recentWork = { drafts: [item('Incident', 'inc-1')], draftCount: 1, recent: [] };
      mount();
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('heading', { name: 'My recent work' })).toBeNull();
      expect(asked).not.toContain('recent-work');
    });
  });

  it('re-reads both review queues when the user returns to Home, even while the cache is still fresh', async () => {
    awaiting = [report(1)];
    const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 60_000 } } });
    const first = render(
      <QueryClientProvider client={client}>
        <HomeScreen />
      </QueryClientProvider>,
    );
    expect(await screen.findByText('26-000001')).toBeInTheDocument();
    await screen.findByRole('heading', { name: 'My recent work' });
    expect(asked.sort()).toEqual(['awaiting', 'recent-work', 'returned']);

    first.unmount();
    asked.length = 0;
    awaiting = [];
    returned = [
      report(4, {
        returnComments: 'Missing witness',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      }),
    ];

    render(
      <QueryClientProvider client={client}>
        <HomeScreen />
      </QueryClientProvider>,
    );
    expect(await screen.findByText('Missing witness')).toBeInTheDocument();
    expect(screen.queryByText('26-000001')).toBeNull();
    await screen.findByRole('heading', { name: 'My recent work' });
    expect(asked.sort()).toEqual(['awaiting', 'recent-work', 'returned']);
  });
});
