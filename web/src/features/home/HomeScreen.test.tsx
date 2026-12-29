// The home page with the session, the settings and its reads replaced: what each role is shown, and that a record type
// the user cannot read is not shown at all, nor asked for.
import type { ReactNode } from 'react';
import { onlineManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

let permissions: string[] = [];
// The roles the user holds: with none, or one the agency made, the page goes by what they may act on (layout.ts).
let roles: string[] = [];
// Their own settings as the server resolves them (the five Home settings among them), and how often they were asked for.
let mySettings: { key: string; value: string }[] = [];
let failMySettings = false;
let askedMySettings = 0;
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
let recentWork: { drafts: unknown[]; draftCount: number; toFinishCount: number; recent: unknown[] } = {
  drafts: [],
  draftCount: 0,
  toFinishCount: 0,
  recent: [],
};
let failRecentWork = false;
// The pinned records (roadmap 5.5) are counted apart from the reads above, which tests list exactly.
let pinned: unknown[] = [];
const askedPins: string[] = [];
// What the user opened lately, as the server lists it, and how many each read asked for.
let opened: unknown[] = [];
const askedRecent: number[] = [];
// Their notifications (roadmap 4.4) have a test of their own, Notifications.test.tsx.
let askedNotices = 0;
// The user's open locks are likewise counted apart from the reads above.
let locks: unknown[] = [];
const askedLocks: string[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    params,
    search,
    className,
    'aria-label': label,
  }: {
    children: ReactNode;
    to: string;
    params?: Record<string, string>;
    search?: object;
    className?: string;
    'aria-label'?: string;
  }) => (
    <a
      className={className}
      aria-label={label}
      href={`/app${to.replace(/\$(\w+)/g, (_, k: string) => params?.[k] ?? '')}${search && Object.keys(search).length ? `?${new URLSearchParams(search as Record<string, string>)}` : ''}`}
    >
      {children}
    </a>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', displayName: 'Demo Visitor 4041', permissions, roles }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/mySettings', async (original) => {
  const actual = await original<typeof import('../../api/mySettings')>();
  return {
    ...actual,
    mySettingsQuery: {
      ...actual.mySettingsQuery,
      queryFn: () => {
        askedMySettings++;
        return failMySettings ? Promise.reject(new Error('down')) : Promise.resolve({ settings: mySettings });
      },
    },
  };
});
// Its own test: FeaturesScreen.test.tsx.
vi.mock('../features-page/FeaturesLink', () => ({ FeaturesLink: () => null }));
// The agency has Records check approved reports (post-MVP item 14), or its settings are still being read, or failed.
let recordsReviewOn = false;
let settingsRead: 'read' | 'pending' | 'failed' = 'read';
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data:
      settingsRead === 'read'
        ? { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', recordsReviewOn }
        : undefined,
    error: settingsRead === 'failed' ? new Error('down') : null,
    isPending: settingsRead === 'pending',
    isLoading: settingsRead === 'pending',
    isError: settingsRead === 'failed',
    isSuccess: settingsRead === 'read',
  }),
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

vi.mock('../recent/api', async (original) => {
  const actual = await original<typeof import('../recent/api')>();
  return {
    ...actual,
    latestRecentQuery: (take: number) => ({
      ...actual.latestRecentQuery(take),
      queryFn: () => {
        askedRecent.push(take);
        return Promise.resolve({ items: opened, pinnedItems: [], keptDays: 30 });
      },
    }),
  };
});

vi.mock('./noticesApi', async (original) => {
  const actual = await original<typeof import('./noticesApi')>();
  return {
    ...actual,
    noticesQuery: (take?: number) => ({
      ...actual.noticesQuery(take),
      queryFn: () => {
        askedNotices++;
        return Promise.resolve({ items: [], totalCount: 0, keptDays: 30 });
      },
    }),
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

// The queues only "Waiting for you" reads, and the agency's numbers, each counted apart from the reads above.
let work: Record<string, unknown> = {};
const askedWork: string[] = [];
vi.mock('./workQueries', async (original) => {
  const actual = await original<typeof import('./workQueries')>();
  const answer = (key: string) => () => {
    askedWork.push(key);
    return Promise.resolve(work[key] ?? page([]));
  };
  return {
    ...actual,
    callsNeedingReportQuery: (mine: boolean) => ({
      ...actual.callsNeedingReportQuery(mine),
      queryFn: answer(mine ? 'my-calls' : 'agency-calls'),
    }),
    nibrsToFixQuery: { ...actual.nibrsToFixQuery, queryFn: answer('nibrs') },
    nibrsRejectedQuery: (kind: 'Rejected' | 'RejectedAfterAcceptance') => ({
      ...actual.nibrsRejectedQuery(kind),
      queryFn: answer(kind === 'Rejected' ? 'nibrs-rejected' : 'nibrs-rejected-after'),
    }),
    duplicateNamesQuery: { ...actual.duplicateNamesQuery, queryFn: answer('duplicates') },
    openReleaseRequestsQuery: { ...actual.openReleaseRequestsQuery, queryFn: answer('release') },
    fieldContactsToReviewQuery: { ...actual.fieldContactsToReviewQuery, queryFn: answer('field-contacts') },
    reportsForRecordsQuery: { ...actual.reportsForRecordsQuery, queryFn: answer('records-to-check') },
    sentBackByRecordsQuery: { ...actual.sentBackByRecordsQuery, queryFn: answer('sent-back-by-records') },
  };
});
let incoming = { open: 0, overdue: 0 };
vi.mock('../../api/incoming', async (original) => {
  const actual = await original<typeof import('../../api/incoming')>();
  return {
    ...actual,
    incomingCountsQuery: {
      ...actual.incomingCountsQuery,
      queryFn: () => {
        askedWork.push('incoming');
        return Promise.resolve(incoming);
      },
    },
  };
});
let summary: unknown = { tiles: [], metadata: { asOfUtc: '2026-12-27T05:00:00Z', captions: [] } };
let offenses: unknown = { columns: [], rows: [], total: { cells: [] } };
let failNumbers: Error | null = null;
const askedNumbers: string[] = [];
vi.mock('./numbers', async (original) => {
  const actual = await original<typeof import('./numbers')>();
  return {
    ...actual,
    homeTilesQuery: {
      ...actual.homeTilesQuery,
      queryFn: () => {
        askedNumbers.push('tiles');
        return failNumbers ? Promise.reject(failNumbers) : Promise.resolve(summary);
      },
    },
    homeOffensesQuery: (from: string, to: string) => ({
      ...actual.homeOffensesQuery(from, to),
      queryFn: () => {
        askedNumbers.push(`offenses ${from.length} ${to.length}`);
        return Promise.resolve(offenses);
      },
    }),
  };
});

const { counts } = await import('../cases/fixtures');
const { ApiProblem } = await import('../../api/problems');
const { HomeScreen } = await import('./HomeScreen');
const { awaitingReviewQuery } = await import('./api');

const mySettingsKey = ['me', 'settings'];
/** The cache of the page mounted last. */
let client: QueryClient;
function mount() {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return mountAgain();
}
/** The page opened again in the same session, with what it read before still in the cache. */
function mountAgain() {
  return render(
    <QueryClientProvider client={client}>
      <HomeScreen />
    </QueryClientProvider>,
  );
}

/** Opens the list of a card of "Waiting for you", or of a line of the person's own work, by the press that shows it. */
const showAll = async (name: RegExp) => (await screen.findByRole('button', { name })).click();

/** A person whose own work is their page: an officer's cards, not the one line under a reviewer's queues. */
const officer = ['records.read', 'incident.read', 'incident.write', 'arrest.read', 'arrest.write'];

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

/** Every part of the page shown, whatever the roles: the tests of a part by its permission. The page by role is below. */
const everyPart = [
  { key: 'HomeReviewWork', value: 'Shown' },
  { key: 'HomeCaseQueues', value: 'Shown' },
  { key: 'HomeRecordsWork', value: 'Shown' },
  { key: 'HomeNumbers', value: 'Full' },
];

beforeEach(() => {
  permissions = [...everything];
  roles = [];
  mySettings = [...everyPart];
  failMySettings = false;
  askedMySettings = 0;
  recordsReviewOn = false;
  settingsRead = 'read';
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
  recentWork = { drafts: [], draftCount: 0, toFinishCount: 0, recent: [] };
  failRecentWork = false;
  pinned = [];
  askedPins.length = 0;
  opened = [];
  askedRecent.length = 0;
  askedNotices = 0;
  locks = [];
  askedLocks.length = 0;
  work = {};
  askedWork.length = 0;
  incoming = { open: 0, overdue: 0 };
  summary = { tiles: [], metadata: { asOfUtc: '2026-12-27T05:00:00Z', captions: [] } };
  offenses = { columns: [], rows: [], total: { cells: [] } };
  failNumbers = null;
  askedNumbers.length = 0;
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

    it('takes no room when the server lists nothing, whatever the reason', async () => {
      mount();
      await waitFor(() => expect(askedPins).toEqual(['pins']));
      await screen.findByText('Nothing is waiting for you.');
      expect(screen.queryByRole('heading', { name: 'Pinned records' })).toBeNull();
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

  describe('recently opened (roadmap 5.1)', () => {
    it('lists the latest five after the pinned records, and passes axe', async () => {
      opened = [
        {
          recordType: 'Name',
          recordId: 'n1',
          recordNumber: 7,
          identifier: 'Carter, Marcus',
          detail: 'born 03/12/1994',
          nameType: 'Person',
          status: null,
          pinned: false,
          lastAtUtc: '2026-12-06T10:00:00Z',
        },
      ];
      pinned = [
        {
          recordType: 'Incident',
          recordId: 'i1',
          recordNumber: 7,
          identifier: '26-000123',
          status: null,
          pinnedAtUtc: '2026-12-06T10:00:00Z',
        },
      ];
      const { container } = mount();
      const heading = await screen.findByRole('heading', { name: 'Recently opened' });
      const section = heading.closest('section') as HTMLElement;
      expect(within(section).getByRole('link', { name: /Carter, Marcus/ })).toHaveAttribute('href', '/app/names/n1');
      expect(askedRecent).toEqual([5]);
      const pins = await screen.findByRole('heading', { name: 'Pinned records' });
      expect(pins.compareDocumentPosition(heading) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      expect((await axe(container)).violations).toEqual([]);
    });

    it('is neither shown nor asked for by a role without records.read', async () => {
      permissions = ['name.read'];
      mount();
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('heading', { name: 'Recently opened' })).toBeNull();
      expect(askedRecent).toEqual([]);
    });
  });

  it('asks for no notifications for a role without records.read (roadmap 4.4)', async () => {
    permissions = ['name.read'];
    mount();
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await new Promise((r) => setTimeout(r, 0));
    expect(screen.queryByRole('heading', { name: 'Notifications' })).toBeNull();
    expect(askedNotices).toBe(0);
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

    it('takes no room when the user holds no lock', async () => {
      mount();
      await waitFor(() => expect(askedLocks).toEqual(['locks']));
      await screen.findByText('Nothing is waiting for you.');
      expect(screen.queryByRole('heading', { name: 'My open locks' })).toBeNull();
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

  it('welcomes the user, offers the ways to start and the queues, reads no record list, and passes axe', async () => {
    awaiting = [report(1)];
    const { container } = mount();
    expect(screen.getByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(screen.getByText('Demo Visitor 4041')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'New incident report' })).toHaveAttribute(
      'href',
      '/app/incidents/start',
    );
    expect(screen.getByRole('link', { name: 'New citation' })).toHaveAttribute('href', '/app/citations/new');
    expect(screen.getByRole('link', { name: 'New arrest' })).toHaveAttribute('href', '/app/arrests/new');
    expect(screen.getByRole('link', { name: 'Search records' })).toHaveAttribute('href', '/app/search');
    expect(await screen.findByRole('heading', { name: /^Reports to review/ })).toBeInTheDocument();
    // Only the queues and the user's own work are read: no record list, whose read is audited as naming the records
    // on its page; and no queue or number these permissions do not open.
    recentWork = { ...recentWork };
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect([...new Set(asked)].sort()).toEqual(['awaiting', 'recent-work', 'returned']);
    expect(askedWork).toEqual([]);
    expect(askedNumbers).toEqual([]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows no way to start, count or queue for a record type the user cannot read, and asks for none', async () => {
    permissions = ['records.read', 'name.read'];
    mount();
    expect(screen.queryByRole('heading', { name: 'Start' })).toBeNull();
    expect(screen.queryByRole('link', { name: /^New / })).toBeNull();
    await screen.findByText('Nothing is waiting for you.');
    expect(screen.queryByRole('link', { name: /^New / })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'The lists you opened' })).toBeNull();
    expect(screen.queryByRole('heading', { name: /numbers/ })).toBeNull();
    // Only the user's own work, which the server limits to the names they may read.
    expect(asked).toEqual(['recent-work']);
    expect(askedWork).toEqual([]);
    expect(askedNumbers).toEqual([]);
  });

  it('offers New only where the user may write, and a field contact only with its place', async () => {
    permissions = [
      'records.read',
      'incident.read',
      'arrest.read',
      'arrest.write',
      'fieldcontact.read',
      'fieldcontact.write',
    ];
    mount();
    expect(await screen.findByRole('link', { name: 'New arrest' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'New incident report' })).toBeNull();
    // Recording a contact needs location.read too, as its route asks.
    expect(screen.queryByRole('link', { name: 'New field contact' })).toBeNull();
  });

  describe('the order of the page', () => {
    const titles = () => screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);

    it('puts starting a report first for someone who writes their own', async () => {
      permissions = ['records.read', 'incident.read', 'incident.write', 'citation.read', 'citation.write'];
      mySettings = [];
      mount();
      await screen.findByText('Nothing is waiting for you.');
      await screen.findByText('Nothing new.');
      expect(titles().slice(0, 3)).toEqual(['Start', 'Notifications', 'Waiting for you']);
    });

    it('puts the queues first for someone who has other people’s records to work', async () => {
      // Whatever the role is called: here, somebody who approves reports and writes their own.
      permissions = ['records.read', 'incident.read', 'incident.write', 'incident.approve'];
      mount();
      await screen.findByText('Nothing is waiting for you.');
      await screen.findByText('Nothing new.');
      expect(titles().slice(0, 3)).toEqual(['Notifications', 'Waiting for you', 'Start']);
    });
  });

  describe('waiting for you', () => {
    const waiting = async () => {
      const block = (await screen.findByRole('heading', { level: 2, name: 'Waiting for you' })).closest('section');
      if (!block) throw new Error('No waiting section');
      return block;
    };
    const records = [
      'records.read',
      'incident.read',
      'name.read',
      'name.merge',
      'nibrs.report',
      'release.read',
      'interface.review',
    ];

    it('gives the records unit a card for each of its queues, the count and the one to take first', async () => {
      permissions = records;
      incoming = { open: 5, overdue: 2 };
      work = {
        nibrs: {
          items: [{ acceptedNumber: '26-004530', changeSummary: 'Changed since the state accepted it: Victim.' }],
          totalCount: 3,
        },
        'nibrs-rejected': {
          items: [{ item: { reportNumber: 'CT2026000006', sourceRecordNumber: 30006 }, sentOn: '2026-12-13' }],
          totalCount: 1,
        },
        'nibrs-rejected-after': {
          items: [{ item: { reportNumber: 'CT2026000009', sourceRecordNumber: 30009 }, sentOn: null }],
          totalCount: 2,
        },
        duplicates: {
          items: [
            {
              first: { recordNumber: 10005 },
              second: { recordNumber: 10031 },
              evidence: [{ description: 'Names sound alike and the date of birth is the same' }],
            },
          ],
          totalCount: 4,
        },
        release: {
          items: [
            {
              id: 'q1',
              number: 'R-2026-000002',
              dueOn: '2026-12-29',
              nextDate: '2026-12-29',
              businessDaysLeft: 2,
              flag: 'DueSoon',
            },
          ],
          totalCount: 2,
        },
      };
      const { container } = mount();
      const block = await waiting();
      const card = async (name: string) =>
        (await within(block).findByRole('heading', { level: 3, name: new RegExp(`^${name}`) })).closest(
          'li',
        ) as HTMLElement;

      const incomingCard = await card('Incoming from other systems');
      expect(within(incomingCard).getByRole('link', { name: 'Incoming from other systems' })).toHaveAttribute(
        'href',
        '/app/incoming',
      );
      expect(within(incomingCard).getByText('2 overdue')).toBeInTheDocument();
      // The count is in the card's name, for a reader who does not see the large figure.
      expect(incomingCard).toHaveAccessibleName(/Incoming from other systems, 5/);

      // The three NIBRS queues are one card while more than one holds a report: how many of each, each opening its own.
      const nibrs = await card('NIBRS reports to fix');
      expect(within(nibrs).getByRole('link', { name: 'NIBRS reports to fix' })).toHaveAttribute(
        'href',
        '/app/nibrs/queue',
      );
      expect(
        within(nibrs)
          .getAllByRole('listitem')
          .map((part) => [part.textContent, within(part).getByRole('link').getAttribute('href')]),
      ).toEqual([
        ['1 the state rejected', '/app/nibrs/queue?queue=rejected'],
        ['3 to resubmit or delete', '/app/nibrs/queue'],
        ['2 rejected after acceptance', '/app/nibrs/queue?queue=rejectedAfter'],
      ]);
      // A possible duplicate is named by its record numbers, never by the people's names.
      expect(within(await card('Possible duplicate names')).getByText(/Names #10005 and #10031/)).toBeVisible();
      const requests = await card('Records requests open');
      expect(within(requests).getByText('Due soon')).toBeInTheDocument();
      expect(
        within(requests).getByRole('link', { name: /R-2026-000002: Dec 29, 2026, 2 business days left/ }),
      ).toHaveAttribute('href', '/app/release/q1');

      expect([...new Set(askedWork)].sort()).toEqual([
        'duplicates',
        'incoming',
        'nibrs',
        'nibrs-rejected',
        'nibrs-rejected-after',
        'release',
      ]);
      expect((await axe(container)).violations).toEqual([]);
    });

    it('shows a new officer the calls the agency owes a report on, and their own once they have some', async () => {
      permissions = ['records.read', 'incident.read', 'incident.write', 'call.read'];
      mySettings = [];
      const call = { id: 'c1', callNumber: 'N104402', typeReceived: 'THEFT', address: '2200 Harrow Ave' };
      work = { 'agency-calls': { items: [call], totalCount: 5 } };
      const first = mount();
      const agency = (await within(await waiting()).findByRole('link', {
        name: 'Calls that need a report',
      })) as HTMLElement;
      expect(agency).toHaveAttribute('href', '/app/calls?need=Needed&hasReport=false&desc=false');
      expect(screen.getByRole('link', { name: 'N104402: THEFT, 2200 Harrow Ave' })).toHaveAttribute(
        'href',
        '/app/calls/c1',
      );
      expect(askedWork).toEqual(['my-calls', 'agency-calls']);
      first.unmount();

      askedWork.length = 0;
      work = { 'my-calls': { items: [call], totalCount: 1 } };
      mount();
      expect(
        await within(await waiting()).findByRole('link', { name: 'Your calls that need a report' }),
      ).toHaveAttribute('href', '/app/calls?need=Needed&hasReport=false&desc=false&mine=true');
      // With calls of their own, the agency's are not read.
      expect(askedWork).toEqual(['my-calls']);
    });

    it('counts a reviewer’s queues from the reads the tables below make, and names the oldest report', async () => {
      awaiting = [report(1), report(2)];
      mount();
      const block = await waiting();
      const heading = await within(block).findByRole('heading', { level: 3, name: /^Reports to review/ });
      expect(heading.closest('li')).toHaveAccessibleName(/Reports to review, 2/);
      expect(within(block).getByRole('link', { name: '26-000001: Theft' })).toHaveAttribute(
        'href',
        '/app/incidents/i1',
      );
    });

    it('says nothing is waiting when no queue holds anything', async () => {
      mount();
      expect(await screen.findByText('Nothing is waiting for you.')).toBeInTheDocument();
    });

    it('never says that nothing is waiting while the browser is offline and nothing was read', async () => {
      onlineManager.setOnline(false);
      try {
        mount();
        expect(await screen.findByText('Checking what is waiting…')).toBeInTheDocument();
        expect(screen.queryByText('Nothing is waiting for you.')).toBeNull();
      } finally {
        onlineManager.setOnline(true);
      }
    });

    it('never says that nothing is waiting when a review queue could not be read', async () => {
      failAwaiting = true;
      mount();
      expect(await screen.findByText(/Could not load everything that is waiting/)).toBeInTheDocument();
      expect(screen.queryByText('Nothing is waiting for you.')).toBeNull();
    });

    it('never says that nothing is waiting while the agency’s settings are being read, or could not be read', async () => {
      settingsRead = 'pending';
      const first = mount();
      expect(await screen.findByText('Checking what is waiting…')).toBeInTheDocument();
      expect(screen.queryByText('Nothing is waiting for you.')).toBeNull();
      first.unmount();

      settingsRead = 'failed';
      mount();
      expect(await screen.findByText(/Some of what may be waiting could not be loaded/)).toBeInTheDocument();
      expect(screen.queryByText('Nothing is waiting for you.')).toBeNull();
    });

    it('says so when a queue could not be read, beside the cards that could', async () => {
      permissions = [...records];
      incoming = { open: 1, overdue: 0 };
      work = { nibrs: Promise.reject(new Error('down')) };
      (work.nibrs as Promise<unknown>).catch(() => undefined);
      mount();
      expect(await screen.findByText(/Could not load everything that is waiting/)).toBeInTheDocument();
      expect(await screen.findByRole('link', { name: 'Incoming from other systems' })).toBeInTheDocument();
    });
  });

  describe('the agency’s numbers', () => {
    const comparison = (value: number, percentChange: number | null) => ({ value, percentChange });
    const tile = (key: string, value: number, lastYear?: { value: number; percentChange: number | null }) => ({
      key,
      title: key,
      value,
      unit: 'Incident',
      howCounted: '',
      priorPeriod: lastYear ? comparison(value, 0) : null,
      samePeriodLastYear: lastYear ?? null,
      report: key === 'arrests' ? { key: 'arrests-by-period', parameters: { relative: 'Last28Days' } } : null,
    });
    const months = Array.from({ length: 12 }, (_, i) => ({
      key: `2026${String(i + 1).padStart(2, '0')}`,
      label: `${['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'][i]} 2026`,
    }));
    const cells = (values: number[], before: number[]) => [
      ...months.map((m, i) => ({
        measure: 'offenses',
        column: m.key,
        value: values[i],
        samePeriodLastYear: comparison(before[i] ?? 0, null),
      })),
      {
        measure: 'offenses',
        column: 'total',
        value: values.reduce((a, b) => a + b, 0),
        samePeriodLastYear: comparison(
          before.reduce((a, b) => a + b, 0),
          20,
        ),
      },
    ];
    const year = [4, 6, 2, 5, 3, 4, 3, 4, 9, 5, 4, 3];
    const yearBefore = [3, 5, 4, 4, 2, 3, 5, 3, 4, 6, 3, 2];
    const withNumbers = () => {
      permissions = ['records.read', 'incident.read', 'arrest.read', 'reports.run'];
      summary = {
        tiles: [
          tile('incidents-entered', 12, comparison(10, 20)),
          tile('arrests', 7, comparison(3, null)),
          tile('cases-open', 8),
          tile('incidents-open', 7),
        ],
        metadata: {
          asOfUtc: '2026-12-27T05:23:00Z',
          provisional: false,
          captions: ['Counts include only the records you may open.'],
        },
      };
      offenses = {
        columns: [...months, { key: 'total', label: 'Total' }],
        rows: [
          { key: '23C', label: '23C Shoplifting', cells: cells(year, yearBefore) },
          { key: '13B', label: '13B Simple Assault', cells: cells([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], []) },
        ],
        total: { cells: cells(year, yearBefore) },
        metadata: {
          asOfUtc: '2026-12-27T05:23:00Z',
          to: '2026-12-26',
          provisional: false,
          captions: ['Counts include only the records you may open.'],
        },
      };
    };

    it('shows the counts against last year, the trend with the year before, and the offense mix, and passes axe', async () => {
      withNumbers();
      const { container } = mount();
      const block = (await screen.findByRole('heading', { level: 2, name: 'The agency’s numbers' })).closest(
        'section',
      ) as HTMLElement;
      const number = async (title: string) =>
        (await within(block).findByRole('heading', { level: 3, name: title })).closest('li') as HTMLElement;

      const entered = await number('Incidents entered');
      expect(within(entered).getByText('12')).toBeInTheDocument();
      expect(within(entered).getByText('Up 20.0% from 10 last year')).toBeInTheDocument();
      // Under ten last year the server gives no percent, and home makes none up.
      expect(within(await number('Arrests')).getByText('3 last year')).toBeInTheDocument();
      expect(within(await number('Arrests')).getByRole('link', { name: 'Arrests' })).toHaveAttribute(
        'href',
        expect.stringContaining('/app/reports/standard/arrests-by-period?period=Last28Days'),
      );
      expect(within(await number('Open cases')).getByText('Now')).toBeInTheDocument();
      // A tile home does not show stays on the Analytics page.
      expect(within(block).queryByText('incidents-open')).toBeNull();

      const trend = within(block).getByText('Offenses by month').closest('figure') as HTMLElement;
      expect(within(trend).getByText('52 in the last 12 months. Up 20.0% from 44 last year')).toBeInTheDocument();
      expect(within(trend).getByText('The 12 months before')).toBeInTheDocument();
      expect(within(trend).getByText('Sep 2026: 9, the 12 months before 4')).toBeInTheDocument();
      // The month is not over, so its point is not read beside eleven whole ones as a fall.
      expect(within(trend).getByText('Dec 2026 so far: 3, the 12 months before 2')).toBeInTheDocument();

      const mix = within(block).getByText('Most reported offenses').closest('figure') as HTMLElement;
      expect(
        within(mix)
          .getAllByRole('listitem')
          .map((li) => li.textContent?.trim()),
      ).toEqual(['23C Shoplifting 52', '13B Simple Assault 1']);

      expect(within(block).getByText('Counts include only the records you may open.')).toBeInTheDocument();
      expect(within(block).getByText('As of Dec 26, 2026, 23:23 CST.')).toBeInTheDocument();
      expect(within(block).getByRole('link', { name: 'Analytics' })).toHaveAttribute('href', '/app/analytics');
      expect(askedNumbers).toEqual(['tiles', 'offenses 10 10']);
      expect((await axe(container)).violations).toEqual([]);
    });

    it('draws no earlier year, and compares with none, when under half of it was counted', async () => {
      withNumbers();
      const few = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 8];
      (offenses as { total: { cells: unknown[] } }).total.cells = cells(year, few);
      mount();
      const trend = (await screen.findByText('Offenses by month')).closest('figure') as HTMLElement;
      expect(within(trend).getByText('52 in the last 12 months')).toBeInTheDocument();
      expect(within(trend).queryByText('The 12 months before')).toBeNull();
    });

    it('draws an earlier year of six months or more, and compares no total with a part of a year', async () => {
      withNumbers();
      (offenses as { total: { cells: unknown[] } }).total.cells = cells(year, [0, 0, 0, 0, 2, 3, 5, 3, 4, 6, 3, 2]);
      mount();
      const trend = (await screen.findByText('Offenses by month')).closest('figure') as HTMLElement;
      expect(within(trend).getByText('52 in the last 12 months')).toBeInTheDocument();
      expect(within(trend).getByText('The 12 months before')).toBeInTheDocument();
    });

    it('reads the offenses only with incident.read, and shows the counts without the charts', async () => {
      withNumbers();
      permissions = ['records.read', 'arrest.read', 'reports.run'];
      mount();
      expect(await screen.findByText('Up 20.0% from 10 last year')).toBeInTheDocument();
      expect(screen.queryByText('Offenses by month')).toBeNull();
      expect(askedNumbers).toEqual(['tiles']);
    });

    it('takes no room when nothing was counted', async () => {
      permissions = ['records.read', 'incident.read', 'reports.run'];
      mount();
      await waitFor(() => expect(askedNumbers).toHaveLength(2));
      await waitFor(() => expect(screen.queryByRole('heading', { name: 'The agency’s numbers' })).toBeNull());
    });

    it('says so when the numbers could not be read, and shows what the other read gave', async () => {
      withNumbers();
      failNumbers = new Error('down');
      mount();
      expect(await screen.findByText(/Could not load the agency's numbers/)).toBeInTheDocument();
      // The charts came, so they are shown, with what they say of whose records they count.
      expect(await screen.findByText('Offenses by month')).toBeInTheDocument();
      expect(screen.getByText('Counts include only the records you may open.')).toBeInTheDocument();
    });

    it('says the figures are being prepared, not that something failed, until they are first built', async () => {
      withNumbers();
      offenses = { columns: [], rows: [], total: { cells: [] } };
      failNumbers = new ApiProblem(503, { code: 'report-facts-building', title: 'Not ready' });
      mount();
      expect(await screen.findByText(/figures are being prepared for the first time/)).toBeInTheDocument();
      expect(screen.queryByText(/Could not load the agency's numbers/)).toBeNull();
      expect(screen.getByRole('button', { name: 'Refresh the numbers' })).toBeInTheDocument();
    });

    it('reads both again on Refresh', async () => {
      withNumbers();
      mount();
      await screen.findByText('Offenses by month');
      askedNumbers.length = 0;
      screen.getByRole('button', { name: 'Refresh the numbers' }).click();
      await waitFor(() => expect(askedNumbers.sort()).toEqual(['offenses 10 10', 'tiles']));
    });
  });

  it('lists the reports awaiting review and those returned, each only for a role its route admits', async () => {
    awaiting = [report(1), report(2, { nibrsErrorCount: 2 })];
    returned = [
      report(3, {
        returnComments: 'Add the victim',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T16:00:00Z',
      }),
      report(4, {
        returnComments: 'Add the suspect',
        returnedByName: 'Sgt. Ortiz',
        returnedAtUtc: '2026-11-27T17:00:00Z',
      }),
    ];
    mount();
    // No list until its card is asked for it: the cards are the page.
    await screen.findByRole('heading', { level: 3, name: /^Reports to review/ });
    expect(screen.queryByRole('grid')).toBeNull();
    await showAll(/Show all 2: Reports to review/);
    // A reviewer's own returned reports are one line under the queues, and open their list the same way.
    await showAll(/2 returned to you/);
    const awaitingTable = await screen.findByRole('grid', { name: 'Reports awaiting my review' });
    expect(within(awaitingTable).getByText('26-000001')).toBeInTheDocument();
    expect(within(awaitingTable).getByText('2 errors')).toBeInTheDocument();
    const returnedTable = screen.getByRole('grid', { name: 'Reports returned to me' });
    expect(within(returnedTable).getByText('Add the victim')).toBeInTheDocument();
    expect(within(returnedTable).getAllByText('Sgt. Ortiz')).toHaveLength(2);

    // In the agency's zone: 15:00 UTC is 09:00 in Chicago.
    expect(within(awaitingTable).getAllByText(/09:00/).length).toBeGreaterThan(0);
    // The lists are the cards' own answers: opening one reads nothing again.
    expect(asked.filter((a) => a === 'awaiting')).toHaveLength(1);
    expect(asked.filter((a) => a === 'returned')).toHaveLength(1);
    // And the same press puts the list away.
    await showAll(/Hide the list: Reports to review/);
    await waitFor(() => expect(screen.queryByRole('grid', { name: 'Reports awaiting my review' })).toBeNull());
  });

  it('lists every report Records sent back, with what to correct, read once with the card above, only while the agency has the check on', async () => {
    const sentBack = (n: number) => ({
      incidentId: `i${n}`,
      recordNumber: 10000 + n,
      incidentNum: `26-00000${n}`,
      lastByName: 'Rita Records',
      lastAtUtc: '2026-11-27T16:00:00Z',
      lastNote: `Add detail ${n}.`,
    });
    work = { 'sent-back-by-records': { items: [sentBack(1), sentBack(2)], totalCount: 2 } };
    permissions = officer;
    mySettings = [];
    const off = mount();
    expect(await screen.findByText('Nothing is waiting for you.')).toBeInTheDocument();
    expect(askedWork).toEqual([]);
    off.unmount();

    recordsReviewOn = true;
    const { container } = mount();
    await showAll(/Show all 2: Sent back by Records/);
    const table = await screen.findByRole('grid', { name: 'Reports sent back by Records' });
    expect(within(table).getByText('Add detail 1.')).toBeInTheDocument();
    expect(within(table).getByText('Add detail 2.')).toBeInTheDocument();
    expect(within(table).getAllByText('Rita Records')).toHaveLength(2);
    expect(await screen.findByRole('link', { name: '26-000001: Add detail 1.' })).toHaveAttribute(
      'href',
      '/app/incidents/i1',
    );
    expect(askedWork).toEqual(['sent-back-by-records']);
    expect((await axe(container)).violations).toEqual([]);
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
      { reviewId: 'ar4', arrestId: 'a4', recordNumber: 20004, arrestNum: 'AR-2026-000004' },
    ];
    mount();
    await showAll(/Show all 2: Arrest reports to review/);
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
      { reviewId: 'ar4', arrestId: 'a4', recordNumber: 20004, arrestNum: 'AR-2026-000004' },
    ];
    mount();
    await showAll(/Show all 2: Arrest reports to review/);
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
      { reviewId: 'ar5', arrestId: 'a5', recordNumber: 20005, arrestNum: 'AR-2026-000005', returnComments: 'Sign it.' },
    ];
    permissions = officer;
    mySettings = [];
    const { container } = mount();
    await showAll(/Show all 2: Arrest reports returned to you/);
    const table = await screen.findByRole('grid', { name: 'Arrest reports returned to me' });
    expect(within(table).getByText('AR-2026-000002')).toBeInTheDocument();
    expect(within(table).getByText('Add the second charge.')).toBeInTheDocument();
    expect(within(table).getByText('Sgt. Ortiz')).toBeInTheDocument();
    expect(table.querySelector('[data-href]')?.getAttribute('data-href')).toBe('/app/arrests/a2');
    expect(askedArrestsReturned).toEqual(['arrests-returned']);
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
      { reviewId: 'ar5', arrestId: 'a5', recordNumber: 20005, arrestNum: 'AR-2026-000005', returnComments: 'Sign it.' },
    ];
    mySettings = [];
    mount();
    await showAll(/Show all 2: Arrest reports returned to you/);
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
      { requestId: 'q2', incidentId: 'i8', recordNumber: 10008, incidentNum: '26-000008', reason: 'A new witness.' },
    ];
    const first = mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(asked).not.toContain('reopen-requests');
    expect(screen.queryByRole('grid', { name: 'Requests to reopen a closed report' })).not.toBeInTheDocument();
    first.unmount();

    permissions = [...everything, 'incident.reopen'];
    mount();
    await showAll(/Show all 2: Requests to reopen a report/);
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
      {
        incidentId: 'i6',
        recordNumber: 10006,
        incidentNum: '26-000006',
        narrativeId: 'n6',
        title: 'Canvass',
        reviewId: 'sr6',
      },
    ];
    permissions = [...everything, 'case.read'];
    const { unmount } = mount();
    await showAll(/Show all 2: Supplements to review/);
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
    await showAll(/Show all 2: Supplements to review/);
    const plain = await screen.findByRole('grid', { name: 'Supplements awaiting my review' });
    const plainRow = within(plain)
      .getAllByRole('row')
      .find((r) => r.getAttribute('data-href'));
    expect(plainRow).toHaveAttribute('data-href', '/app/incidents/i7');
  });

  it('does not ask for the supplements awaiting review without incident.approve, and says so when they cannot be read', async () => {
    permissions = ['records.read', 'incident.read', 'incident.write'];
    const first = mount();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(askedSupplements).toEqual([]);
    first.unmount();

    permissions = [...everything];
    failSupplements = true;
    mount();
    expect(await screen.findByText(/Could not load everything that is waiting/)).toBeInTheDocument();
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
    await showAll(/2 supplements to finish/);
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
    expect(await screen.findByText(/Could not load everything that is waiting/)).toBeInTheDocument();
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
    mySettings = [];
    mount();
    // One report: the card names it, and has no list to open.
    const card = (await screen.findByRole('heading', { level: 3, name: /^Reports returned to you/ })).closest('li');
    expect(within(card as HTMLElement).getByRole('link', { name: '26-000003: Add the victim' })).toHaveAttribute(
      'href',
      '/app/incidents/i3',
    );
    expect(within(card as HTMLElement).queryByRole('button')).toBeNull();
    expect(asked.sort()).toEqual(['recent-work', 'returned']);
  });

  it('does not ask a reviewer who may not write for the reports returned to them', async () => {
    awaiting = [report(1)];
    permissions = ['records.read', 'incident.read', 'incident.approve'];
    mount();
    await screen.findByRole('heading', { level: 3, name: /^Reports to review/ });
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(asked.sort()).toEqual(['awaiting', 'recent-work']);
  });

  it('shows no list when both queues are empty, and says so when one could not be read', async () => {
    mount();
    await screen.findByText('Nothing is waiting for you.');
    expect(asked.sort()).toEqual(['awaiting', 'recent-work', 'returned']);
    expect(screen.queryByRole('heading', { name: 'The lists you opened' })).toBeNull();
    failAwaiting = true;
    mount();
    expect(await screen.findByText(/Could not load everything that is waiting/)).toBeInTheDocument();
  });

  it('drops the classic home sections: no counts, activity or map placeholder, and no link to the classic home', () => {
    mount();
    for (const title of ['Current records', 'Recent activity', 'Activity map'])
      expect(screen.queryByRole('heading', { name: title })).toBeNull();
    expect(screen.queryByRole('link', { name: /classic home page/ })).toBeNull();
  });

  describe('cases waiting', () => {
    const withCases = [...everything, 'case.read', 'case.supervise'];
    const waiting = async () => {
      const block = (await screen.findByRole('heading', { level: 2, name: 'Waiting for you' })).closest('section');
      if (!block) throw new Error('No waiting section');
      return block;
    };

    it('gives who supervises cases a card for each queue that holds somebody up, and their own cases one line', async () => {
      permissions = withCases;
      caseCounts = {
        mine: 3,
        myTasks: 2,
        myOverdueTasks: 1,
        toScreen: 4,
        unassigned: 0,
        awaitingApproval: 0,
        stalled: 2,
      };
      mount();
      const block = await waiting();
      const link = (name: RegExp | string) => within(block).getByRole('link', { name });
      expect(await within(block).findByRole('link', { name: 'Cases to screen' })).toHaveAttribute(
        'href',
        '/app/cases?queue=screening',
      );
      expect(link('Cases to screen').closest('li')).toHaveAccessibleName(/Cases to screen, 4/);
      // The queues looked over now and then, on one card: a count and a link each.
      expect(link('Cases to watch')).toHaveAttribute('href', '/app/cases');
      expect(link('2 no recent activity')).toHaveAttribute('href', '/app/cases?queue=stalled');
      for (const zero of [/no investigator/, /to approve/, /\d overdue$/, /to file/])
        expect(within(block).queryByRole('link', { name: zero })).toBeNull();
      // Their own cases are one line under the queues, with the tasks that are late.
      const own = within(block).getByRole('list', { name: 'Your own work' });
      expect(within(own).getByRole('link', { name: /3 cases/ })).toHaveAttribute('href', '/app/cases?queue=mine');
      expect(within(own).getByText('1 task overdue')).toBeInTheDocument();
      // Never asked for the task rows: that route is audited as a list of up to 500 cases.
      expect(asked).not.toContain('my-tasks');
      expect(asked).toContain('case-counts');
    });

    it('puts a person’s cases and their tasks on one card where their own work is the page', async () => {
      permissions = [...officer, 'case.read'];
      mySettings = [];
      caseCounts = { mine: 3, myTasks: 2, myOverdueTasks: 1, toScreen: 4 };
      mount();
      const block = await waiting();
      const card = (await within(block).findByRole('link', { name: 'Your cases' })).closest('li') as HTMLElement;
      expect(card).toHaveAccessibleName(/Your cases, 3/);
      expect(within(card).getByRole('link', { name: '2 open' })).toHaveAttribute('href', '/app/cases?queue=tasks');
      expect(within(card).getByText('1 task overdue')).toBeInTheDocument();
      expect(within(block).queryByRole('link', { name: /to screen/ })).toBeNull();
    });

    it('shows a user without case.supervise only their own counts, not the agency queues', async () => {
      permissions = [...everything, 'case.read'];
      // The agency shows everyone the case queues: a setting never gives a queue to somebody who may not work it.
      mySettings = [{ key: 'HomeCaseQueues', value: 'Shown' }];
      caseCounts = { mine: 2, toScreen: 4, unassigned: 7, awaitingApproval: 2, overdue: 3, stalled: 5, toFile: 1 };
      mount();
      const block = await waiting();
      expect(await within(block).findByRole('link', { name: /2 cases/ })).toBeInTheDocument();
      for (const agency of [
        /Cases to/,
        /Cases with/,
        /Case requests/,
        /to screen/,
        /unassigned/,
        /awaiting approval/,
        /overdue/,
        /no recent activity/,
        /to file/,
      ])
        expect(within(block).queryByRole('link', { name: agency })).toBeNull();
    });

    it('shows no case card when every count is zero, and does not ask for tasks when there are none', async () => {
      permissions = withCases;
      mount();
      await waitFor(() => expect(asked).toContain('case-counts'));
      expect(await screen.findByText('Nothing is waiting for you.')).toBeInTheDocument();
      expect(screen.queryByRole('link', { name: /cases/i })).toBeNull();
      expect(asked).not.toContain('my-tasks');
    });

    it('never asks for the task rows, for any role', async () => {
      for (const extra of [[], ['case.supervise']]) {
        permissions = [...everything, 'case.read', ...extra];
        caseCounts = { myTasks: 8, myOverdueTasks: 2 };
        const { unmount } = mount();
        await screen.findByRole('link', { name: /8 open tasks/ });
        unmount();
      }
      expect(asked).toContain('case-counts');
      expect(asked).not.toContain('my-tasks');
    });

    it('is not shown, and nothing is asked, without case.read', async () => {
      caseCounts = { mine: 3 };
      mount();
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('link', { name: 'Your cases' })).toBeNull();
      expect(asked).not.toContain('case-counts');
      expect(asked).not.toContain('my-tasks');
    });

    it('is not shown, and nothing is asked, with case.read but not incident.read, which the server refuses', async () => {
      permissions = [...everything.filter((p) => p !== 'incident.read'), 'case.read', 'case.supervise'];
      caseCounts = { mine: 3 };
      mount();
      await new Promise((r) => setTimeout(r, 0));
      expect(screen.queryByRole('link', { name: 'Your cases' })).toBeNull();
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
        toFinishCount: 2,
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
        toFinishCount: 0,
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
      recentWork = {
        drafts: [item('Incident', 'inc-1', { activity: 'FromCall' })],
        draftCount: 1,
        toFinishCount: 1,
        recent: [],
      };
      mount();
      const drafts = within(await section()).getByRole('grid', { name: 'My drafts' });
      expect(within(drafts).getByText(/^Started from a dispatch call .*09:00/)).toBeInTheDocument();
    });

    it('says how many drafts there are when it shows only the last ten', async () => {
      recentWork = {
        drafts: Array.from({ length: 10 }, (_, n) => item('Incident', `inc-${n}`)),
        draftCount: 14,
        toFinishCount: 14,
        recent: [],
      };
      mount();
      const block = await section();
      expect(within(block).getByText('The first 10 of your 14 drafts.')).toBeInTheDocument();
      // No other record: that list takes no room.
      expect(within(block).queryByRole('heading', { name: 'Recently created or changed' })).toBeNull();
    });

    it('takes no room, rather than showing anyone else’s records, when the user has no work', async () => {
      mount();
      await waitFor(() => expect(asked).toContain('recent-work'));
      await screen.findByText('Nothing is waiting for you.');
      expect(screen.queryByRole('heading', { name: 'My recent work' })).toBeNull();
      expect(screen.queryByRole('grid')).toBeNull();
    });

    it('says so when it could not be read', async () => {
      failRecentWork = true;
      mount();
      expect(await screen.findByText(/Could not load your recent work/)).toBeInTheDocument();
    });

    it('is neither shown nor asked for by a role that reads none of incidents, arrests, citations and names', async () => {
      permissions = ['records.read', 'case.read'];
      recentWork = { drafts: [item('Incident', 'inc-1')], draftCount: 1, toFinishCount: 1, recent: [] };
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
    expect(await screen.findByRole('link', { name: '26-000001: Theft' })).toBeInTheDocument();
    await waitFor(() => expect(asked).toContain('recent-work'));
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
    expect(await screen.findByRole('link', { name: '1 returned to you' })).toHaveAttribute('href', '/app/incidents/i4');
    expect(screen.queryByRole('link', { name: '26-000001: Theft' })).toBeNull();
    await waitFor(() => expect(asked).toContain('recent-work'));
    expect(asked.sort()).toEqual(['awaiting', 'recent-work', 'returned']);
  });

  describe('the page by the person’s job', () => {
    const sergeant = [
      ...everything,
      'arrest.approve',
      'name.merge',
      'nibrs.report',
      'release.read',
      'interface.review',
      'reports.run',
    ];
    const waiting = async () =>
      (await screen.findByRole('heading', { level: 2, name: 'Waiting for you' })).closest('section') as HTMLElement;

    it('shows a patrol supervisor the reports to review, and reads none of the records unit’s queues', async () => {
      roles = ['Supervisor'];
      permissions = sergeant;
      mySettings = [];
      awaiting = [report(1), report(2)];
      incoming = { open: 5, overdue: 0 };
      work = {
        duplicates: {
          items: [{ first: { recordNumber: 1 }, second: { recordNumber: 2 }, evidence: [] }],
          totalCount: 4,
        },
      };
      const { container } = mount();
      const block = await waiting();
      expect(await within(block).findByRole('heading', { level: 3, name: /^Reports to review/ })).toBeInTheDocument();
      expect(within(block).queryByRole('link', { name: 'Incoming from other systems' })).toBeNull();
      expect(within(block).queryByRole('link', { name: 'Possible duplicate names' })).toBeNull();
      // Not read, so not written to the audit log either, until the sergeant asks.
      expect(askedWork).toEqual([]);
      // The buttons stand under the queues, and the numbers are three counts at the foot (none was counted here).
      const titles = screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);
      expect(titles.indexOf('Waiting for you')).toBeLessThan(titles.indexOf('Start'));
      expect(askedNumbers).toEqual(['tiles']);
      expect((await axe(container)).violations).toEqual([]);

      // One press at the foot shows the other queues the role may work, for this visit.
      const other = screen.getByRole('region', { name: 'Other work you can do' });
      expect(within(other).getByText(/You can also work the records queues/)).toBeInTheDocument();
      within(other).getByRole('button', { name: 'Show them' }).click();
      expect(await within(block).findByRole('link', { name: 'Incoming from other systems' })).toBeInTheDocument();
      expect(await within(block).findByRole('link', { name: 'Possible duplicate names' })).toBeInTheDocument();
      // More than one kind of work now: each group of cards has its name.
      expect(within(block).getByRole('list', { name: 'Review' })).toBeInTheDocument();
      expect(within(block).getByRole('list', { name: 'Records' })).toBeInTheDocument();
      expect(within(other).getByRole('button', { name: 'Hide them' })).toHaveAttribute('aria-expanded', 'true');
    });

    it('shows a records clerk the records queues, no New buttons and no numbers', async () => {
      roles = ['Records'];
      permissions = ['records.read', 'incident.read', 'incident.write', 'name.read', 'name.merge', 'reports.run'];
      mySettings = [];
      work = {
        duplicates: {
          items: [{ first: { recordNumber: 1 }, second: { recordNumber: 2 }, evidence: [] }],
          totalCount: 4,
        },
      };
      mount();
      expect(
        await within(await waiting()).findByRole('link', { name: 'Possible duplicate names' }),
      ).toBeInTheDocument();
      expect(screen.queryByRole('link', { name: /^New / })).toBeNull();
      expect(screen.queryByRole('heading', { name: /numbers/ })).toBeNull();
      expect(askedNumbers).toEqual([]);
      expect(screen.queryByRole('region', { name: 'Other work you can do' })).toBeNull();
    });

    it('shows the calls the agency owes a report on to a reviewer with the queues, and not to the records unit', async () => {
      const call = { id: 'c1', callNumber: 'N104402', typeReceived: 'THEFT', address: '2200 Harrow Ave' };
      roles = ['Supervisor'];
      permissions = [...sergeant, 'call.read'];
      mySettings = [];
      work = { 'agency-calls': { items: [call], totalCount: 5 } };
      const first = mount();
      const block = await waiting();
      expect(await within(block).findByRole('link', { name: 'Calls that need a report' })).toBeInTheDocument();
      // The shift's, not the sergeant's own.
      expect(within(block).queryByText('Your own work')).toBeNull();
      expect(askedWork).toEqual(['my-calls', 'agency-calls']);
      first.unmount();

      // A clerk may write a report, and the patrol shift's calls are still not theirs: they are not read.
      askedWork.length = 0;
      roles = ['Records'];
      permissions = ['records.read', 'incident.read', 'incident.write', 'call.read', 'name.read', 'name.merge'];
      work = {
        'agency-calls': { items: [call], totalCount: 5 },
        duplicates: {
          items: [{ first: { recordNumber: 1 }, second: { recordNumber: 2 }, evidence: [] }],
          totalCount: 4,
        },
      };
      mount();
      expect(
        await within(await waiting()).findByRole('link', { name: 'Possible duplicate names' }),
      ).toBeInTheDocument();
      expect(screen.queryByRole('link', { name: 'Calls that need a report' })).toBeNull();
      expect([...askedWork].sort()).toEqual(['duplicates', 'my-calls']);
    });

    it('gives an officer the New buttons first, their own work as cards, and no numbers', async () => {
      roles = ['Officer'];
      permissions = [...officer, 'reports.run'];
      mySettings = [];
      returned = [report(3, { returnComments: 'Add the victim' })];
      mount();
      await within(await waiting()).findByRole('heading', { level: 3, name: /^Reports returned to you/ });
      const titles = screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);
      expect(titles.slice(0, 3)).toEqual(['Start', 'Notifications', 'Waiting for you']);
      expect(askedNumbers).toEqual([]);
    });

    it('follows what the agency, the role or the person set over the role’s page', async () => {
      roles = ['Supervisor'];
      permissions = sergeant;
      // A small agency whose sergeant does the records work, and wants no buttons or numbers.
      mySettings = [
        { key: 'HomeRecordsWork', value: 'Shown' },
        { key: 'HomeNewButtons', value: 'Hidden' },
        { key: 'HomeNumbers', value: 'Hidden' },
      ];
      incoming = { open: 5, overdue: 0 };
      mount();
      expect(
        await within(await waiting()).findByRole('link', { name: 'Incoming from other systems' }),
      ).toBeInTheDocument();
      expect(screen.queryByRole('link', { name: /^New / })).toBeNull();
      expect(askedNumbers).toEqual([]);
      expect(screen.queryByRole('region', { name: 'Other work you can do' })).toBeNull();
    });

    it('shows the role’s page when the person’s settings could not be read', async () => {
      roles = ['Supervisor'];
      permissions = sergeant;
      failMySettings = true;
      awaiting = [report(1)];
      mount();
      expect(await screen.findByRole('heading', { level: 3, name: /^Reports to review/ })).toBeInTheDocument();
      expect(askedWork).toEqual([]);
      expect(askedMySettings).toBe(1);

      // Asked again and failing again (the window comes back into focus): the page stays, and reads no list anew.
      const before = [...asked];
      await act(() => client.refetchQueries({ queryKey: mySettingsKey }));
      expect(askedMySettings).toBe(2);
      expect(screen.getByRole('heading', { level: 3, name: /^Reports to review/ })).toBeInTheDocument();
      expect(asked).toEqual(before);
    });

    it('takes an opened list away with its card on "Hide them", and says nothing of a queue no longer asked for', async () => {
      roles = ['Admin'];
      permissions = everything;
      mySettings = [];
      awaiting = [report(1), report(2)];
      failSupplements = true;
      mount();
      const other = await screen.findByRole('region', { name: 'Other work you can do' });
      await userEvent.click(within(other).getByRole('button', { name: 'Show them' }));
      await userEvent.click(await screen.findByRole('button', { name: /Show all 2: Reports to review/ }));
      expect(await screen.findByRole('grid', { name: 'Reports awaiting my review' })).toBeInTheDocument();
      expect(await screen.findByText(/Could not load everything that is waiting/)).toBeInTheDocument();

      await userEvent.click(within(other).getByRole('button', { name: 'Hide them' }));
      expect(screen.queryByRole('grid', { name: 'Reports awaiting my review' })).toBeNull();
      expect(screen.queryByText(/Could not load everything that is waiting/)).toBeNull();
      expect(await screen.findByText('Nothing is waiting for you.')).toBeInTheDocument();
    });

    it('keeps the way to close an open list when only one report is left in it', async () => {
      roles = ['Supervisor'];
      permissions = sergeant;
      mySettings = [];
      awaiting = [report(1), report(2)];
      mount();
      await userEvent.click(await screen.findByRole('button', { name: /Show all 2: Reports to review/ }));
      awaiting = [report(1)];
      await act(() => client.refetchQueries({ queryKey: awaitingReviewQuery.queryKey }));
      await userEvent.click(await screen.findByRole('button', { name: /Hide the list: Reports to review/ }));
      expect(screen.queryByRole('grid', { name: 'Reports awaiting my review' })).toBeNull();
      expect(screen.getByRole('button', { name: /Show all 1: Reports to review/ })).toHaveFocus();
    });

    it('drops a part the person turned off, though the page read it a moment ago', async () => {
      const call = { id: 'c1', callNumber: 'N104402', typeReceived: 'THEFT', address: '2200 Harrow Ave' };
      roles = ['Officer'];
      permissions = [...officer, 'call.read', 'reports.run'];
      mySettings = [{ key: 'HomeNumbers', value: 'Full' }];
      work = { 'agency-calls': { items: [call], totalCount: 5 } };
      const first = mount();
      expect(await screen.findByRole('link', { name: 'Calls that need a report' })).toBeInTheDocument();
      await waitFor(() => expect(askedNumbers).toHaveLength(2));
      first.unmount();

      mySettings = [
        { key: 'HomeNumbers', value: 'Brief' },
        { key: 'HomeNewButtons', value: 'Hidden' },
      ];
      await client.refetchQueries({ queryKey: mySettingsKey, type: 'all' });
      mountAgain();
      expect(await screen.findByText('Nothing is waiting for you.')).toBeInTheDocument();
      expect(screen.queryByRole('link', { name: 'Calls that need a report' })).toBeNull();
      expect(screen.queryByText('Offenses by month')).toBeNull();
    });
  });
});
