// The arrest record mounted with its record and the agency settings as fixtures: the router, the session and the API
// are replaced, so this checks what the screen shows from what the API returns.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { onTestFinished, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { addCharge } from './chargeLines';
import { ApiProblem } from '../../api/problems';
import { markArrestDeleted, type Arrest } from './api';
import { dateTimeParts, dateTimeValue, setDateTime } from '../../test/dateTime';
import { focusHasCome, recentForm, recentRecord } from '../../test/recentFields';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  state: 'TX',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
};
let user = {
  userId: 'me',
  permissions: ['arrest.read', 'arrest.write', 'charge.read', 'records.read', 'incident.read'],
};
let record: Arrest;
/** When set, a read of the arrest waits for it: the save's re-read held open. */
let heldRead: Promise<void> | undefined;
/** When true, the save holds the reads after it open until `releaseRead` is called. */
let holdReadsAfterSave = false;
/** When true, every read of the arrest fails (a role that may save but not read, or offline). */
let readFails = false;
/** When true, the save makes every read after it fail. */
let failReadsAfterSave = false;
let releaseRead: () => void = () => undefined;
const saved: unknown[] = [];
/** The agency's ArrestType picklist setting: whether it requires a type. */
let typeRequired = false;
const incA = 'aaaa0000-0000-4000-8000-000000000001';
const incB = 'aaaa0000-0000-4000-8000-000000000002';
let linkedIncidents: unknown[] = [];
/** The next save's answer: undefined is a 204, an Error is a refusal. */
let saveAnswer: unknown;
/** How many times the lock was renewed. */
let renewals = 0;
/** The answer to Modify (the lock acquire): undefined takes the lock, an Error refuses it. */
let acquireAnswer: unknown;
/** The arrest report's review read: undefined fails it (as for an agency that never read one in these tests). */
let reviewAnswer: unknown;
/** The reasons amendments were started with (POST /arrests/{id}/amendments, #501). */
const amendedWith: string[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => vi.fn(),
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id],
    queryFn: () =>
      readFails
        ? Promise.reject(new Error('offline'))
        : heldRead
          ? heldRead.then(() => record)
          : Promise.resolve(record),
  }),
  arrestChargesQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'charges'],
    queryFn: () =>
      Promise.resolve(
        !savedLine
          ? []
          : [
              {
                chargeId: 'c1',
                offenseName: 'Robbery',
                levelLabel: 'Felony 2',
                statuteLabel: 'PC 29.02',
                dpsOffenseCode: '12990003',
                nibrsLabel: '120',
                isActive: true,
                isCitationEligible: false,
                linkedAtUtc: '2026-11-20T20:31:00',
                ucrCode: '120',
                chargeLevel: 'Felony',
                arrestLine: { lineId: 'l1', sequence: 1, offenseDate: null, familyViolence: null, ...savedLine },
              },
            ],
      ),
  }),
  arrestCustodyQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'custody'],
    queryFn: async () => (await import('./custodyFixtures')).custodyRecord(),
  }),
  saveArrestCustody: () => Promise.resolve(undefined),
  arrestAffidavitsQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'affidavits'],
    queryFn: () => Promise.resolve({ title: 'Probable cause affidavit', canWrite: false, affidavits: [] }),
  }),
  arrestSendingQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'sending'],
    queryFn: () => Promise.resolve({ destinations: [], courtOrdersLeftOut: true }),
  }),
  arrestTrackingQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'tracking'],
    queryFn: () =>
      Promise.resolve({
        bookingNumber: null,
        stateTrackingNumber: null,
        stateIdNumber: null,
        chargeNumbers: [{ lineId: 'l1', numbers: ['A001'] }],
        version: 'v1',
        sameNumber: [],
        missingDueOn: null,
        saidByOthers: [],
        labels: { stateTrackingNumber: 'TRN', shortChargeNumber: 'TRS', chargeNumber: 'TRS' },
      }),
  }),
  arrestIncidentsQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'incidents'],
    queryFn: () => Promise.resolve(linkedIncidents),
  }),
  // As the server answers with excludeVoidedAndArchived (api.test.ts checks it is sent): no voided or archived ones.
  incidentSearchQuery: (term: string) => ({
    queryKey: ['incidents', 'search', term],
    queryFn: () =>
      Promise.resolve({
        page: {
          items: [
            {
              id: incB,
              recordNumber: 10022,
              status: 'Open',
              reviewStatus: 'Pending',
              details: { incidentNum: '26-000222', description: 'Theft' },
            },
          ],
        },
      }),
    enabled: term.length > 0,
  }),
  nameSearchQuery: (term: string) => ({
    queryKey: ['names', 'search', term],
    queryFn: () =>
      Promise.resolve({
        items: term.startsWith('Doe')
          ? [{ id: base.nameId, recordNumber: 10001, lastOrBusinessName: 'Doe', firstName: 'John' }]
          : [
              {
                id: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
                recordNumber: 10050,
                lastOrBusinessName: 'Roe',
                firstName: 'Rick',
                socialSecurityNumber: '***-**-9999',
              },
            ],
      }),
    enabled: term.length > 0,
  }),
  arrestNarrativesQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'narratives'],
    queryFn: () => Promise.resolve([]),
  }),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () =>
      Promise.resolve(
        type === 'Ethnicity'
          ? [
              { id: 'eth-h', label: 'Hispanic or Latino' },
              { id: 'eth-n', label: 'Not Hispanic or Latino' },
            ]
          : [],
      ),
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  picklistSettingQuery: (type: string) => ({
    queryKey: ['setting', type, typeRequired],
    queryFn: () => Promise.resolve({ picklistType: type, isRequired: typeRequired }),
  }),
  arrestReviewQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'review'],
    queryFn: () => (reviewAnswer ? Promise.resolve(reviewAnswer) : Promise.reject(new Error('offline'))),
  }),
  startArrestAmendment: (_id: string, reason: string) => {
    amendedWith.push(reason);
    return Promise.resolve();
  },
  arrestLockRoutes: () => ({
    acquire: () => (acquireAnswer instanceof Error ? Promise.reject(acquireAnswer) : Promise.resolve()),
    renew: () => {
      renewals += 1;
      return Promise.resolve();
    },
    release: () => Promise.resolve(),
    releaseUrl: '/api/v1/arrests/x/lock',
  }),
  saveArrest: async (_id: string, body: unknown) => {
    saved.push(body);
    if (failReadsAfterSave) readFails = true;
    if (holdReadsAfterSave)
      heldRead = new Promise<void>((r) => {
        releaseRead = r;
      });
    if (!(saveAnswer instanceof Error)) return saveAnswer;
    // As the HTTP client does (api/client.ts): every refusal is reported, so a lock refusal reaches the lock.
    if (saveAnswer instanceof ApiProblem) {
      const { lockEvents } = await import('../../locks/lockEvents');
      lockEvents.reportProblem(saveAnswer, '/api/v1/arrests/x');
    }
    throw saveAnswer;
  },
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', ids],
    queryFn: () => Promise.resolve({ other: 'Officer Diaz' }),
  }),
}));

const locA = 'dddddddd-dddd-4ddd-8ddd-dddddddddd01';
const locB = 'dddddddd-dddd-4ddd-8ddd-dddddddddd02';
const place = (id: string, street: string, recordNumber: number) => ({
  id,
  recordNumber,
  streetLine: street,
  city: 'Plano',
  zip: '75074',
});
/** What the arrest says of its one charge, as last read. */
let savedLine: { counts: number } | undefined = { counts: 1 };
/** The in-effect requests (GET /charges/in-effect), as { on, ids }. */
const inEffectAsked: { on: string; ids: readonly string[] }[] = [];
/** When set, the in-effect request fails. */
let inEffectFails = false;
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  // The server's rule, not the raw dates: no charge was in effect on Nov 21, 2026; every one was on any other date.
  chargesInEffectQuery: (on: string, ids: readonly string[]) => ({
    queryKey: ['charges', 'in-effect', on, [...ids]],
    queryFn: () => {
      inEffectAsked.push({ on, ids: [...ids] });
      if (inEffectFails) return Promise.reject(new Error('in-effect failed'));
      return Promise.resolve(ids.map((id) => ({ chargeId: id, inEffect: on !== '2026-11-21' })));
    },
  }),
  chargeSearchQuery: (q: string, effectiveOn: string | undefined) => ({
    queryKey: ['charges', 'search', q, effectiveOn ?? null],
    queryFn: () =>
      Promise.resolve([
        {
          id: 'c2',
          offenseName: 'Theft',
          levelLabel: 'Misdemeanor A',
          statuteCitation: 'PC 31.03',
          isActive: true,
          isCitationEligible: false,
          // Its raw dates say repealed before the arrest date; only the server's answer decides the warning.
          effectiveFrom: '2020-01-01',
          effectiveTo: '2026-01-01',
        },
      ]),
  }),
  locationSearchQuery: (text: string) => ({
    queryKey: ['locations', 'search', text],
    queryFn: () => Promise.resolve({ items: [place(locB, '200 Elm St', 20002)] }),
  }),
  locationQuery: (lid: string) => ({
    queryKey: ['locations', 'detail', lid],
    queryFn: () => Promise.resolve(lid === locA ? place(locA, '100 Main St', 20001) : place(locB, '200 Elm St', 20002)),
  }),
}));

/** The arrest's photos as GET /arrests/{id}/mugshots answers them (classic retirement B11). */
let photos: unknown[] = [];
// Why no stop can be recorded from the arrest, as its page tells the stop section (tested by itself).
let stopBlocked: string | undefined;
// The restrictions line is the shared panel's, tested on its own (components/RestrictionsPanel.test.tsx).
vi.mock('../../components/RestrictionsPanel', () => ({
  RestrictionsPanel: (props: object) => <span data-testid="restrictions">{JSON.stringify(props)}</span>,
}));
vi.mock('../field-contacts/StopOnRecord', () => ({
  StopOnRecord: ({ record: of }: { record: { blocked?: string } }) => {
    stopBlocked = of.blocked;
    return null;
  },
}));
vi.mock('../photos/photosApi', async (original) => ({
  ...(await original<typeof import('../photos/photosApi')>()),
  photosQuery: (owner: { kind: string; id: string }) => ({
    queryKey: [owner.kind, 'mugshots', owner.id],
    queryFn: () => Promise.resolve(photos),
  }),
}));
/** The arrest's NIBRS report as GET /arrests/{id}/nibrs answers it (classic retirement B11). */
let nibrsReport: unknown;
vi.mock('./arrestNibrs', async (original) => ({
  ...(await original<typeof import('./arrestNibrs')>()),
  arrestNibrsOwner: (aid: string, _user: unknown, _enabled: unknown, editable = true) => ({
    kind: 'Arrest',
    recordId: aid,
    report: { queryKey: ['arrests', 'detail', aid, 'nibrs'], queryFn: () => Promise.resolve(nibrsReport) },
    codeLists: {
      queryKey: ['arrest-nibrs-code-lists'],
      queryFn: async () => (await import('../nibrs/arrestee/testLists')).arresteeLists,
    },
    save: () => Promise.resolve(),
    setLink: () => Promise.resolve(),
    mayWrite: user.permissions.includes('arrest.write') && editable,
    enabled: () => true,
  }),
}));

// The agency's officers an arrest can name (post-MVP item 1), as GET /arrests/officer-choices answers.
vi.mock('../incidents/api', async (original) => ({
  ...(await original<typeof import('../incidents/api')>()),
  officerChoicesQuery: (record: string) => ({
    queryKey: [record, 'officer-choices'],
    queryFn: () =>
      Promise.resolve([
        { userId: 'me', name: 'Mia Me', badgeNumber: '1001', canReport: true },
        { userId: 'u-olga', name: 'Olga Officer', badgeNumber: '2002', canReport: true },
      ]),
  }),
}));

const { ArrestScreen } = await import('./ArrestScreen');
const { arrestTypeDraftWarning } = await import('./arrestForm');
const { handOver } = await import('./handover');

const id = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const base: Arrest = {
  id,
  recordNumber: 30001,
  agencyId: 'a',
  jurisdictionId: 'j',
  nameId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  nameRecordNumber: 10001,
  suspectName: 'Doe, John',
  arrestedAt: '2026-11-20T14:30:00',
  arrestedAtZone: 'CST',
  arrestedAtTimeUnknown: false,
  arrestNum: 'AR-1',
  status: 'Open',
  isFinalized: false,
  isLocked: false,
  lockedByUserId: null,
  createdBy: 'other',
  modifiedBy: null,
  createdAtUtc: '2026-11-20T20:31:00',
  updatedAtUtc: '2026-11-20T20:31:00',
  version: 'version-1',
  atTimeOfName: {
    sourceNameId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
    sourceNameRecordNumber: 10001,
    nameType: 'Person',
    lastOrBusinessName: 'Doe',
    firstName: 'John',
    dateOfBirth: '1990-11-21T00:00:00',
    socialSecurityNumber: '***-**-1234',
    isCitizen: false,
  },
};

/** The banner's Save (the form has one Save, in the lock banner). */
const firstSave = () => screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement;

let client: QueryClient;
let recent: ReturnType<typeof recentForm>;

function mount(setup?: (c: QueryClient) => void, modify?: boolean) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  setup?.(client);
  recent = recentForm();
  return render(
    <QueryClientProvider client={client}>
      {recent.around(<ArrestScreen id={id} modify={modify} />)}
    </QueryClientProvider>,
  );
}

describe('the arrest record', () => {
  beforeEach(async () => {
    inEffectAsked.length = 0;
    saveAnswer = undefined;
    heldRead = undefined;
    holdReadsAfterSave = false;
    readFails = false;
    failReadsAfterSave = false;
    acquireAnswer = undefined;
    reviewAnswer = undefined;
    amendedWith.length = 0;
    typeRequired = false;
    linkedIncidents = [
      {
        linkId: 'l1',
        incidentId: incA,
        incidentRecordNumber: 10011,
        incidentNum: '26-000111',
        arrestId: id,
        linkedAtUtc: '2026-11-20T20:31:00',
      },
    ];
    record = base;
    user = {
      userId: 'me',
      permissions: ['arrest.read', 'arrest.write', 'charge.read', 'records.read', 'incident.read', 'name.read'],
    };
    photos = [];
    nibrsReport = { ...(await import('../nibrs/arrestee/testLists')).emptyReport(id), kind: 'Arrest' };
  });

  it('shows the arrest as recorded: its time on the clock with its zone, the SSN only as the mask', async () => {
    const { container } = mount();
    expect(await screen.findByRole('heading', { level: 1, name: /^Arrest #30001/ })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Arrested at' })).toHaveValue('Nov 20, 2026, 14:30 CST');
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-1234');
    expect(screen.getByRole('textbox', { name: 'Age at arrest (computed)' })).toHaveValue('35');
    expect(await screen.findByText('Robbery')).toBeInTheDocument();
    expect(screen.getByText('Felony 2 · PC 29.02 · DPS 12990003 · NIBRS 120')).toBeInTheDocument();
    expect(screen.getByText(/by Officer Diaz/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Modify/ })).toBeInTheDocument();
    // The classic page went in B11b: no link back to it, by name or by address.
    expect(screen.queryByRole('link', { name: /classic view/ })).toBeNull();
    expect(container.querySelector(`a[href="/arrests/${base.recordNumber}"]`)).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says the charge, then who, what, when and where, at the top', async () => {
    record = { ...base, locationId: locA, primaryMugshotUrl: '/mugshots/1' };
    user = { ...user, permissions: [...user.permissions, 'location.read'] };
    const { container } = mount();
    expect(await screen.findByRole('heading', { level: 1, name: 'Arrest #30001 Robbery' })).toBeInTheDocument();
    const cells = container.querySelector('[data-record-summary]') as HTMLElement;
    expect(await within(cells).findByText('100 Main St')).toBeInTheDocument();
    expect(within(cells).getByText('Doe, John')).toBeInTheDocument();
    expect(within(cells).getByRole('img', { name: 'Mugshot of Doe, John' })).toBeInTheDocument();
    expect(await within(cells).findByText('Where the person went is not recorded')).toBeInTheDocument();
    expect(within(cells).getByText('Nov 20, 2026, 14:30 CST')).toBeInTheDocument();
    expect(document.title).toBe('Doe, John — Authority Records');
    expect((await axe(container)).violations).toEqual([]);
  });

  const reviewOf = (reviewStatus: string, canApprove: boolean) =>
    ({
      reviewStatus,
      reviewStatusLabel: reviewStatus,
      approvalRequired: true,
      pendingReviewId: null,
      history: [],
      amendments: [],
      actions: { canSubmit: false, canApproveNow: false, canApprove, canReturn: false, canWithdraw: false },
    }) as never;
  const isAbove = async (container: HTMLElement) => {
    const review = await screen.findByRole('heading', { name: /^Supervisor review/ });
    const cells = container.querySelector('[data-record-summary]') as Element;
    return Boolean(review.compareDocumentPosition(cells) & Node.DOCUMENT_POSITION_FOLLOWING);
  };

  it('keeps a review with something left to do above the four, and an approval with nothing left below them', async () => {
    reviewAnswer = reviewOf('Pending', true);
    const waiting = mount();
    expect(await isAbove(waiting.container)).toBe(true);
    waiting.unmount();

    reviewAnswer = reviewOf('Approved', false);
    const settled = mount();
    expect(await isAbove(settled.container)).toBe(false);
  });

  it('leaves a review used above the four where it is once approved, so nothing open in it closes', async () => {
    const history = [{ reviewId: 'r1', submittedAtUtc: '2026-11-21T10:00:00', outcomeLabel: 'Waiting' }];
    reviewAnswer = { ...(reviewOf('Pending', false) as object), history };
    const { container } = mount();
    const list = (await screen.findByText('Review history (1)')).closest('details') as HTMLDetailsElement;
    await userEvent.click(within(list).getByText('Review history (1)'));
    reviewAnswer = { ...(reviewOf('Approved', false) as object), history };
    await act(() => client.invalidateQueries({ queryKey: ['arrests'] }));
    await waitFor(() =>
      expect(screen.getByRole('heading', { name: /^Supervisor review/ })).toHaveTextContent('Approved'),
    );
    expect(await isAbove(container)).toBe(true);
    expect(list).toBeInTheDocument();
    expect(list.open).toBe(true);
  });

  it('shows the arrest’s restrictions in its header', async () => {
    mount();
    expect(JSON.parse((await screen.findByTestId('restrictions')).textContent)).toEqual({
      type: 'arrests',
      id,
      noun: 'arrest',
      recordKey: ['arrests', 'detail', id],
    });
  });

  it('offers Print report only with records.print and arrest.read', async () => {
    user = { userId: 'me', permissions: ['arrest.read'] };
    const { unmount } = mount();
    await screen.findByText('You can read this arrest but not edit it.');
    expect(screen.queryByRole('button', { name: 'Print report' })).toBeNull();
    unmount();
    user = { userId: 'me', permissions: ['arrest.read', 'records.print'] };
    mount();
    expect(await screen.findByRole('button', { name: 'Print report' })).toBeInTheDocument();
  });

  it('offers no Modify on a closed arrest, and says why', async () => {
    record = { ...base, status: 'Closed' };
    mount();
    expect(await screen.findByText('This arrest is closed, so it can no longer be edited.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull();
  });

  it('offers no Modify without arrest.write', async () => {
    user = { userId: 'me', permissions: ['arrest.read'] };
    mount();
    expect(await screen.findByText('You can read this arrest but not edit it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull();
    // Charges, incidents, narratives and the name the user cannot read are not shown at all, not as "none".
    expect(screen.queryByRole('heading', { name: 'Charges' })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Incidents' })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Narratives' })).toBeNull();
    expect(screen.queryByText('Arrestee', { selector: 'dt' })).toBeNull();
  });

  it('lets an arrest with no linked name get one here, or points elsewhere without the name search', async () => {
    record = { ...base, nameId: null };
    const { unmount } = mount();
    expect(await screen.findByText(/Choose the arrestee in Modify/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Modify/ })).toBeInTheDocument();
    unmount();
    user = { userId: 'me', permissions: ['arrest.read', 'arrest.write'] };
    mount();
    expect(await screen.findByText(/cannot search names/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull();
  });

  it('offers no stop to record from an arrest of nobody or of a business: the server names no driver', async () => {
    const blocked = async (change: Partial<Arrest>) => {
      record = { ...base, ...change };
      const { unmount } = mount();
      await screen.findByRole('heading', { level: 1 });
      unmount();
      return stopBlocked;
    };
    expect(await blocked({})).toBeUndefined();
    expect(await blocked({ nameId: null, atTimeOfName: null })).toMatch(/Choose the arrestee first/);
    expect(await blocked({ atTimeOfName: { ...base.atTimeOfName, nameType: 'Business' } as never })).toMatch(
      /names a business/,
    );
  });

  it('copies the details again from the name record on save, with undo, and asks before discarding edits (classic B11)', async () => {
    saved.length = 0;
    mount();
    // Not offered outside Modify.
    await screen.findByRole('textbox', { name: 'Arrest number' });
    expect(screen.queryByRole('button', { name: 'Copy from the name record' })).toBeNull();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.click(screen.getByRole('button', { name: 'Copy from the name record' }));
    expect(screen.getByText(/Will be copied again from the name record when you save/)).toBeInTheDocument();
    // The details recorded are not shown as if they would stay, and focus is on the button that undoes the copy.
    expect(screen.queryByRole('textbox', { name: 'Place of birth' })).toBeNull();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Keep the details recorded' })).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Keep the details recorded' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Copy from the name record' })).toHaveFocus());
    // With an edit to the details: asked first, and the edit goes.
    await userEvent.type(screen.getByRole('textbox', { name: 'Place of birth' }), 'Plano');
    await userEvent.click(screen.getByRole('button', { name: 'Copy from the name record' }));
    const dialog = await screen.findByRole('alertdialog', { name: "Discard your changes to the arrestee's details?" });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard and copy' }));
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ nameId: base.nameId, refreshAtTimeOfName: true, atTimeOfName: null });
  });

  it('offers no copy from the name record without name.read, which the server copies under', async () => {
    user = { userId: 'me', permissions: ['arrest.read', 'arrest.write', 'records.read'] };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(screen.queryByRole('button', { name: 'Copy from the name record' })).toBeNull();
  });

  it("shows the arrest's photos, changed only in Modify, and none without records.read (classic B11)", async () => {
    photos = [
      {
        id: 'p1',
        ownerType: 'Arrest',
        ownerId: id,
        fileName: 'front.jpg',
        contentType: 'image/jpeg',
        fileSizeBytes: 2048,
        publicUrl: '/mugshots/p1',
        capturedAtUtc: '2026-11-20T20:31:00Z',
        linkedAtUtc: '2026-11-20T20:31:00Z',
        isPrimary: true,
        displayOrder: 1,
      },
    ];
    // Changed under records.write and arrest.write, as the server checks.
    user = { ...user, permissions: [...user.permissions, 'records.write'] };
    const { unmount } = mount();
    const card = await screen.findByRole('region', { name: 'Photos' });
    expect(await within(card).findByRole('img', { name: /Mugshot of Doe, John, taken/ })).toBeInTheDocument();
    expect(within(card).getByText('Press Modify to add, change or remove photos.')).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: 'Add a photo' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(await within(card).findByRole('button', { name: 'Add a photo' })).toBeInTheDocument();
    expect(within(card).getByRole('list', { name: 'Photos of this arrest' })).toBeInTheDocument();
    unmount();
    user = { userId: 'me', permissions: ['arrest.read', 'arrest.write'] };
    mount();
    await screen.findByRole('textbox', { name: 'Arrest number' });
    expect(screen.queryByRole('region', { name: 'Photos' })).toBeNull();
  });

  it('offers no photo change without records.write, or on a closed arrest, even in Modify', async () => {
    // The base user holds arrest.write but not records.write, which the server's photo changes need.
    const { unmount } = mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const card = screen.getByRole('region', { name: 'Photos' });
    expect(within(card).queryByRole('button', { name: 'Add a photo' })).toBeNull();
    expect(within(card).queryByText('Press Modify to add, change or remove photos.')).toBeNull();
    unmount();
    user = { ...user, permissions: [...user.permissions, 'records.write'] };
    record = { ...base, status: 'Closed' };
    mount();
    const closed = await screen.findByRole('region', { name: 'Photos' });
    await screen.findByText(/can no longer be edited/);
    expect(within(closed).queryByText('Press Modify to add, change or remove photos.')).toBeNull();
    expect(within(closed).queryByRole('button', { name: 'Add a photo' })).toBeNull();
  });

  it('says the NIBRS fields change in Modify only where the arrest can be edited', async () => {
    const { unmount } = mount();
    const open = await screen.findByRole('region', { name: 'NIBRS' });
    expect(await within(open).findByText(/change while the arrest is edited/)).toBeInTheDocument();
    unmount();
    record = { ...base, status: 'Closed' };
    mount();
    const closed = await screen.findByRole('region', { name: 'NIBRS' });
    await within(closed).findByText(/Not reported yet/);
    expect(within(closed).queryByText(/change while the arrest is edited/)).toBeNull();
  });

  it('asks before Release drops NIBRS fields typed and not saved', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const section = screen.getByRole('region', { name: 'NIBRS' });
    await userEvent.click(await within(section).findByRole('button', { name: 'Edit NIBRS fields' }));
    await userEvent.type(within(section).getByRole('textbox', { name: /Age \(DE 47\)/ }), '34');
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    expect(await screen.findByRole('alertdialog', { name: 'Discard your changes?' })).toBeInTheDocument();
  });

  it("shows the arrest's NIBRS report, its fields edited only in Modify (classic B11)", async () => {
    mount();
    const section = await screen.findByRole('region', { name: 'NIBRS' });
    expect(
      await within(section).findByText(/Not reported yet: the arrest is reported once it is opened/),
    ).toBeInTheDocument();
    expect(within(section).queryByRole('button', { name: 'Edit NIBRS fields' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(await within(section).findByRole('button', { name: 'Edit NIBRS fields' })).toBeInTheDocument();
  });

  it('says a date-only arrest has no time of day', async () => {
    record = { ...base, arrestedAt: '2026-11-19T00:00:00', arrestedAtTimeUnknown: true };
    mount();
    expect(await screen.findByRole('textbox', { name: 'Arrested at' })).toHaveValue('Nov 19, 2026, time unknown');
  });

  it('in edit mode, sends what the user changed and the rest as read, and passes axe', async () => {
    saved.length = 0;
    const { container } = mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    expect(await screen.findByText(/You are editing/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-2');
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      arrestNum: 'AR-2',
      arrestedAt: '2026-11-20T14:30:00',
      arrestedAtChoice: null,
      atTimeOfName: null,
      nameId: base.nameId,
      // Nothing staged: the arrest keeps its officers.
      officers: null,
    });
  });

  it('records the arrestee’s ethnicity beside the race, from the agency’s Ethnicity list', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    const section = await screen.findByRole('region', { name: 'Arrestee at the time of arrest' });
    expect(within(section).getByRole('button', { name: /Race/ })).toBeInTheDocument();
    await userEvent.click(within(section).getByRole('button', { name: /Ethnicity/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Hispanic or Latino' }));
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ atTimeOfName: { ethnicityId: 'eth-h' } });
  });

  it('shows the arrest’s officers and sends the ones staged in Modify whole with the save (post-MVP item 1)', async () => {
    saved.length = 0;
    record = {
      ...base,
      officers: [{ id: 'o1', role: 'Arresting', userId: 'me', name: 'Mia Me', badgeNumber: '1001', otherAgency: null }],
    };
    mount();
    const officers = await screen.findByRole('region', { name: 'Officers' });
    expect(within(officers).getByText('Mia Me (#1001)')).toBeInTheDocument();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.click(
      within(officers).getByRole('button', { name: /Name the transporting officer from the agency/ }),
    );
    await userEvent.click(await screen.findByRole('option', { name: 'Olga Officer (#2002)' }));
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      officers: [
        { role: 'Arresting', userId: 'me' },
        { role: 'Transporting', userId: 'u-olga' },
      ],
    });
  });

  it('reads the marks at its top again after a save, which may name a juvenile', async () => {
    saved.length = 0;
    mount((c) => c.setQueryData(['restrictions', 'arrests', id, 'marks'], { categories: [], canRestrict: false }));
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(client.getQueryState(['restrictions', 'arrests', id, 'marks'])?.isInvalidated).toBe(false);
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    await waitFor(() =>
      expect(client.getQueryState(['restrictions', 'arrests', id, 'marks'])?.isInvalidated).toBe(true),
    );
  });

  it('saves an arrest that is not final without the type the agency requires, warning; a final one needs it', async () => {
    saved.length = 0;
    typeRequired = true;
    const view = mount();
    // Not in view mode, where nothing can be saved: asked once the setting has been read.
    const modify = await screen.findByRole('button', { name: /Modify/ });
    await waitFor(() => expect(client.getQueryData(['setting', 'ArrestType', true])).toBeDefined());
    expect(screen.queryByText(arrestTypeDraftWarning)).toBeNull();
    await userEvent.click(modify);
    expect(await screen.findByText(arrestTypeDraftWarning)).toBeInTheDocument();
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ arrestTypeId: null });
    view.unmount();

    // Final: the save is refused without a type, as the server refuses it, and the field no longer warns.
    saved.length = 0;
    record = { ...base, isFinalized: true };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.click(firstSave());
    expect((await screen.findAllByText('Choose the arrest type.')).length).toBeGreaterThan(0);
    expect(saved).toHaveLength(0);
    expect(screen.queryByText(arrestTypeDraftWarning)).toBeNull();
  });

  it('shows an arrest recorded in another zone under that zone until the time is changed', async () => {
    record = { ...base, arrestedAtZone: 'EST' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(dateTimeParts('Arrested at').time).toHaveAccessibleDescription(/^EST .*Recorded in EST\./);
    expect(screen.getByText('A cleared number is not generated again.')).toBeVisible();
    setDateTime('Arrested at', '2026-11-20T10:15');
    expect(dateTimeParts('Arrested at').time).toHaveAccessibleDescription(/^CST /);
  });

  it('asks again which of a repeated hour once the time is changed, never reusing the old answer', async () => {
    saved.length = 0;
    record = { ...base, arrestedAt: '2026-11-01T01:30:00', arrestedAtZone: 'CDT' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    setDateTime('Arrested at', '2027-11-07T01:30');
    await userEvent.click(firstSave());
    expect(await screen.findByRole('link', { name: /Which time: Choose which of the two times/ })).toBeInTheDocument();
    expect(saved).toHaveLength(0);
  });

  it('puts a server validation error on the field it names, keeping what was typed', async () => {
    saveAnswer = new ApiProblem(400, {
      status: 400,
      code: 'validation',
      title: 'Validation failed',
      errors: { ArrestedAt: ['Arrest time cannot be in the future.'] },
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    setDateTime('Arrested at', '2026-11-25T10:00');
    await userEvent.click(firstSave());
    expect(await screen.findByText('Arrest time cannot be in the future.')).toBeInTheDocument();
    expect(dateTimeValue('Arrested at')).toBe('2026-11-25T10:00');
    expect(dateTimeParts('Arrested at').date).toHaveAttribute('aria-invalid', 'true');
    expect(dateTimeParts('Arrested at').time).toHaveAttribute('aria-invalid', 'true');
  });

  it('does not put snapshot edits on another arrestee, and offers the newest version', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('textbox', { name: 'Place of birth' }), 'Plano');
    // Another user links the arrest to someone else; the re-read arrives while this form is dirty.
    record = { ...base, nameId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', suspectName: 'Roe, Rick' };
    client.setQueryData(['arrests', 'detail', id], record);
    await userEvent.click(firstSave());
    expect(await screen.findByText('The arrestee changed while you were editing')).toBeInTheDocument();
    expect(saved).toHaveLength(0);
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(screen.getByRole('textbox', { name: 'Place of birth' })).toHaveValue('');
  });

  it('sends a field another user changed meanwhile as they left it, not as this screen loaded it', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-9');
    // The re-read arrives while this form is dirty: the type someone else set must survive this user's save.
    record = { ...base, arrestTypeId: 'type-set-by-another-user' };
    client.setQueryData(['arrests', 'detail', id], record);
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ arrestNum: 'AR-9', arrestTypeId: 'type-set-by-another-user' });
  });

  it("sends the version the edit began from, not a newer read's, so the server can refuse a save over another", async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-9');
    // Another user saved meanwhile: a newer version arrives while this form has edits.
    record = { ...base, arrestTypeId: 'type-set-by-another-user', version: 'version-2' };
    client.setQueryData(['arrests', 'detail', id], record);
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ expectedVersion: 'version-1' });
  });

  it('keeps a keystroke a newer read lands with, still unsaved, and saves it against the version the edit began from', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    // The keystroke and another user's newer version arrive in the same render: the form's last render was clean.
    // (React batches the two, so the reset already saw the edit here; this holds the reset to it if that changes.)
    act(() => {
      fireEvent.input(number, { target: { value: 'AR-77' } });
      record = { ...base, arrestTypeId: 'type-set-by-another-user', version: 'version-2' };
      client.setQueryData(['arrests', 'detail', id], record);
    });
    expect(number).toHaveValue('AR-77');
    // Still unsaved: Release asks first.
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    const ask = await screen.findByRole('alertdialog');
    await userEvent.click(within(ask).getByRole('button', { name: /Keep editing|Cancel/ }));
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ arrestNum: 'AR-77', expectedVersion: 'version-1' });
  });

  it('offers no second Save while the save waits for its re-read, though its answer has reset the form', async () => {
    saved.length = 0;
    saveAnswer = { ...base, arrestNum: 'AR-9', version: 'version-2' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-9');
    holdReadsAfterSave = true;
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    // The answer is in the cache and the form has been reset to it; the re-read is still out.
    await waitFor(() => expect(screen.getByRole('button', { name: /Saving/ })).toBeDisabled());
    await userEvent.keyboard('{Control>}s{/Control}');
    expect(saved).toHaveLength(1);
    holdReadsAfterSave = false;
    heldRead = undefined;
    releaseRead();
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(saved).toHaveLength(1);
  });

  it('after a 204 whose read failed, the next save sends no version rather than the one its own save replaced', async () => {
    saved.length = 0;
    saveAnswer = undefined;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-9');
    failReadsAfterSave = true;
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ expectedVersion: 'version-1' });
    await waitFor(() => expect(screen.queryByRole('button', { name: /Saving/ })).toBeNull());
    failReadsAfterSave = false;
    readFails = false;
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-10');
    // A later read (a refetch on focus) brings the version this user's own save made: the edit still began from the
    // unknown version, not from that one, and not from the one before the save.
    record = { ...base, arrestNum: 'AR-9', version: 'version-2' };
    client.setQueryData(['arrests', 'detail', id], record);
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(2));
    expect(saved[1]).toMatchObject({ arrestNum: 'AR-10', expectedVersion: null });
  });

  it('says nothing of Modify on the narratives card of an arrest that cannot be modified', async () => {
    user = { userId: 'me', permissions: ['arrest.read', 'arrest.write', 'records.read', 'records.write'] };
    record = { ...base, status: 'Closed' };
    mount();
    const card = await screen.findByRole('region', { name: 'Narratives' });
    expect(await within(card).findByText(/No narratives on this arrest yet\./)).toBeInTheDocument();
    expect(within(card).queryByText(/Press Modify/)).toBeNull();
  });

  it('keeps an unsent narrative when the arrest is closed after Release', async () => {
    user = { userId: 'me', permissions: ['arrest.read', 'arrest.write', 'records.read', 'records.write'] };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const card = screen.getByRole('region', { name: 'Narratives' });
    const addForm = await within(card).findByRole('form', { name: 'Add a narrative' });
    await userEvent.type(within(addForm).getByRole('textbox', { name: /^Narrative/ }), 'Not lost.');
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    await waitFor(() => expect(screen.queryByText(/You are editing/)).toBeNull());
    // Closed meanwhile (by this user's Close, or another user's): the text typed is still there to send or copy.
    record = { ...base, status: 'Closed', version: 'version-2' };
    client.setQueryData(['arrests', 'detail', id], record);
    await screen.findByText('This arrest is closed, so it can no longer be edited.');
    expect(within(card).getByRole('textbox', { name: /^Narrative/ })).toHaveValue('Not lost.');
  });

  it('after a save, the next save sends the version that save made', async () => {
    saved.length = 0;
    saveAnswer = { ...base, arrestNum: 'AR-9', version: 'version-2' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-9');
    record = saveAnswer as Arrest;
    await userEvent.click(firstSave());
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-10');
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(2));
    expect(saved[0]).toMatchObject({ expectedVersion: 'version-1' });
    expect(saved[1]).toMatchObject({ expectedVersion: 'version-2' });
  });

  it('shows a save refused for a newer version like a lost lock: read only, until the newest version is shown', async () => {
    saved.length = 0;
    saveAnswer = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Conflict', detail: 'Changed.' });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-9');
    await userEvent.click(firstSave());
    expect(await screen.findByText('This arrest changed since you began editing')).toBeInTheDocument();
    // The edit is over: the lock goes, so do Save and Modify, and focus goes to the message.
    await waitFor(() => expect(screen.queryByText(/You are editing/)).toBeNull());
    await waitFor(() => expect(document.getElementById('arrest-version-conflict')).toHaveFocus());
    expect(screen.queryByRole('button', { name: /^Save/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    // What was typed stays, read only, so it can be copied.
    expect(number).toHaveValue('AR-9');
    expect(number).toHaveAttribute('readonly');
    expect(saved).toHaveLength(1);
    // No lifecycle action runs over the values waiting on screen.
    expect(screen.queryByRole('button', { name: 'Close' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
    // The typed values go only with the user's word, and focus lands on the form, not the page body.
    await userEvent.click(await screen.findByRole('button', { name: 'Discard and show the newest' }));
    expect(screen.getByRole('textbox', { name: 'Arrest number' })).toHaveValue('AR-1');
    expect(screen.queryByText('This arrest changed since you began editing')).toBeNull();
    expect(screen.getByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Details' })).toHaveFocus());
    expect(screen.getByRole('button', { name: 'Close' })).toBeInTheDocument();
  });

  it('answers as not found for an arrest deleted in this tab, with its record still cached, and reads nothing', async () => {
    mount((c) => {
      c.setQueryData(['arrests', 'detail', id], base);
      markArrestDeleted(c, id);
    });
    expect(await screen.findByRole('heading', { level: 1, name: /not found/i })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    // Restored elsewhere since: Try again clears the mark and reads the arrest.
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    // Focus goes to the arrest's heading, not the page body.
    await waitFor(() => expect(screen.getByRole('heading', { level: 1 })).toHaveFocus());
  });

  it('reads an arrest again on Try again when Back finds it deleted here with its record gone from the cache', async () => {
    // Back to the arrest after the list opened: only the mark is left, and the screen's read was set up with no fetch allowed.
    mount((c) => markArrestDeleted(c, id));
    expect(await screen.findByRole('heading', { level: 1, name: /not found/i })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    // Restored elsewhere since: Try again reads it.
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { level: 1 })).toHaveFocus());
  });

  it('keeps the version the edit began from while only links or charges are staged', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    // Nothing typed: only another arrestee staged.
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), 'Roe');
    await screen.findByRole('option', { name: /Roe, Rick/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    // Another user saved meanwhile (while this lock had lapsed): the newer read arrives with a clean form.
    record = { ...base, arrestTypeId: 'type-set-by-another-user', version: 'version-2' };
    client.setQueryData(['arrests', 'detail', id], record);
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ expectedVersion: 'version-1' });
  });

  it('moves focus to the SSN field when the masked number is replaced or kept', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.click(screen.getByRole('button', { name: 'Replace SSN' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveFocus());
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('');
    await userEvent.click(screen.getByRole('button', { name: 'Keep current SSN' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveFocus());
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-1234');
  });

  it('renders nothing about incidents for a user without incident.read (or with Incidents switched off)', async () => {
    user = { userId: 'me', permissions: ['arrest.read', 'arrest.write', 'charge.read', 'records.read'] };
    record = { ...base, primaryIncidentId: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd', primaryIncidentNum: '26-000123' };
    mount();
    expect(await screen.findByRole('heading', { name: 'Charges' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Incidents' })).toBeNull();
    expect(screen.queryByText('Primary incident')).toBeNull();
    expect(screen.queryByText('26-000123')).toBeNull();
  });

  it('links an incident, makes it primary and unlinks the old one, all in the one save', async () => {
    saved.length = 0;
    record = { ...base, primaryIncidentId: incA, primaryIncidentNum: '26-000111' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    // The primary has no Unlink.
    expect(screen.queryByRole('button', { name: 'Unlink 26-000111' })).toBeNull();
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(screen.getByRole('button', { name: 'Make 26-000222 primary' }));
    await userEvent.click(screen.getByRole('button', { name: 'Unlink 26-000111' }));
    expect(screen.getByText('To be unlinked on save')).toBeInTheDocument();
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      primaryIncidentId: incB,
      incidentIdsToAdd: [incB],
      incidentIdsToRemove: [incA],
      atTimeOfName: null,
    });
  });

  it('changes the arrestee: the server copies their details, and none of their identifiers are shown', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), 'Roe');
    const option = await screen.findByRole('option', { name: /Roe, Rick/ });
    expect(option).not.toHaveTextContent('9999');
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(screen.getByText(/Will be copied from Roe, Rick/)).toBeInTheDocument();
    // The previous person's details are not shown under the new name, where they would read as Roe's.
    expect(screen.queryByRole('textbox', { name: 'Place of birth' })).toBeNull();
    expect(screen.queryByText(/1234/)).toBeNull();
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ nameId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', atTimeOfName: null });
  });

  it('asks before discarding snapshot edits for another arrestee', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('textbox', { name: 'Place of birth' }), 'Plano');
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), 'Roe');
    await screen.findByRole('option', { name: /Roe, Rick/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    const dialog = await screen.findByRole('alertdialog', { name: 'Change the arrestee?' });
    expect(dialog).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Discard and change' }));
    // Undone, the details come back as they were recorded: the edit was discarded.
    await userEvent.click(screen.getByRole('button', { name: 'Undo the change of arrestee' }));
    expect(screen.getByRole('textbox', { name: 'Place of birth' })).toHaveValue('');
  });

  it('changes the arrestee to a person from the Recent panel, as the search does (roadmap 5.1)', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    recent.use(recentRecord('Name', 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', 'Roe, Rick'), 'Arrestee');
    expect(screen.getByText(/Will be copied from Roe, Rick/)).toBeInTheDocument();
    // The field's own Undo stands: no second one beside it.
    expect(screen.getByRole('button', { name: 'Undo the change of arrestee' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ nameId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', atTimeOfName: null });
  });

  it('offers nothing to undo once the arrestee from the Recent panel is saved, though the editing goes on', async () => {
    saved.length = 0;
    const roe = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
    saveAnswer = { ...base, nameId: roe, version: 'version-2' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    recent.use(recentRecord('Name', roe, 'Roe, Rick'), 'Arrestee');
    expect(recent.line()).toBe('Roe, Rick will be the arrestee on save.');
    record = saveAnswer as Arrest;
    await userEvent.click(firstSave());
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(recent.line()).toBeUndefined();
    expect(recent.undo()).toBe(false);
  });

  it('offers nothing to undo once the location from the Recent panel is saved, though the editing goes on', async () => {
    saved.length = 0;
    user = { ...user, permissions: [...user.permissions, 'location.read'] };
    saveAnswer = { ...base, locationId: locB, version: 'version-2' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    recent.use(recentRecord('Location', locB, '200 Elm St'), 'Location');
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
    record = saveAnswer as Arrest;
    await userEvent.click(firstSave());
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(saved[0]).toMatchObject({ locationId: locB });
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    expect(recent.undo()).toBe(false);
  });

  it('lets go of what was typed in the search when a person comes from the Recent panel, as a choice there does', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const search = () => screen.getByRole('combobox', { name: 'Change the arrestee' });
    await userEvent.type(search(), 'Ro');
    recent.use(recentRecord('Name', 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', 'Roe, Rick'), 'Arrestee');
    expect(search()).toHaveValue('');
  });

  it('puts back what was staged for the arrestee with a phone’s Undo', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    recent.use(recentRecord('Name', 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', 'Roe, Rick'), 'Arrestee');
    recent.use(recentRecord('Name', 'dddddddd-cccc-4ccc-8ccc-cccccccccccc', 'Lee, Ann'), 'Arrestee');
    expect(screen.getByText(/Will be copied from Lee, Ann/)).toBeInTheDocument();
    recent.undo();
    expect(screen.getByText(/Will be copied from Roe, Rick/)).toBeInTheDocument();
  });

  it('asks before a person from the Recent panel discards snapshot edits, and says who is the arrestee already', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    recent.use(recentRecord('Name', base.nameId ?? '', 'Doe, John'), 'Arrestee');
    // Read out, and shown beside the field, which looks as it did.
    await focusHasCome();
    expect(screen.getAllByText('Doe, John is already the arrestee.')).toHaveLength(2);
    await userEvent.type(screen.getByRole('textbox', { name: 'Place of birth' }), 'Plano');
    recent.use(recentRecord('Name', 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', 'Roe, Rick'), 'Arrestee');
    await screen.findByRole('alertdialog', { name: 'Change the arrestee?' });
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('textbox', { name: 'Place of birth' })).toHaveValue('Plano');
    expect(screen.queryByText(/Will be copied from/)).toBeNull();
  });

  it('takes a person or a place from the Recent panel only while it is edited', async () => {
    user = { ...user, permissions: [...user.permissions, 'location.read'] };
    mount();
    await userEvent.click(
      await screen.findByRole('button', { name: /Modify/ }).then((modify) => {
        expect([recent.offers('person'), recent.offers('place')]).toEqual([[], []]);
        return modify;
      }),
    );
    await screen.findByText(/You are editing/);
    expect([recent.offers('person'), recent.offers('place')]).toEqual([['Arrestee'], ['Location']]);
  });

  it('shows a refusal for an incident under review on the incidents, keeping what was staged', async () => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'incident.review.pending',
      title: 'Incident under review',
      detail: "This report is waiting for review, so it can't be changed. Its author can withdraw the submission.",
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(firstSave());
    // The server names no incident: the screen says which staged link waits for review.
    expect(await screen.findByText(/Waiting for review: 26-000222/)).toBeInTheDocument();
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
  });

  it.each([
    ['custody record', 'arrest.custody.pseudonym'],
    ['narratives and files', 'arrest.pseudonym'],
  ])('shows on the incidents that a victim hidden in the %s keeps the arrest on one', async (_, code) => {
    const detail = 'Only a user who may see the victim’s name can take the arrest off it.';
    saveAnswer = new ApiProblem(422, { status: 422, code, title: 'Refused', detail });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(firstSave());
    expect(await within(screen.getByRole('region', { name: /Incidents/ })).findByText(detail)).toBeInTheDocument();
  });

  it.each([
    ['incident.link.voided', 'This incident has been voided.', 'Voided'],
    ['incident.link.archived', 'This incident has been archived.', 'Archived'],
  ])(
    "shows a %s refusal on the incidents in the server's words, on the incident it names",
    async (code, detail, why) => {
      saveAnswer = new ApiProblem(422, {
        status: 422,
        code,
        title: 'Incident not linkable',
        detail,
        incidentId: incB,
        incidentRecordNumber: 10022,
      });
      mount();
      await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
      await screen.findByText(/You are editing/);
      await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
      await screen.findByRole('option', { name: /26-000222/ });
      await userEvent.keyboard('{ArrowDown}{Enter}');
      await userEvent.click(firstSave());
      const incidents = screen.getByRole('region', { name: /Incidents/ });
      expect(await within(incidents).findByText(new RegExp(detail))).toBeInTheDocument();
      expect(
        within(incidents).getByText(new RegExp(`The incident links were not saved: 26-000222 is ${why.toLowerCase()}`)),
      ).toBeInTheDocument();
      expect(within(incidents).getByText(`${why}: the link was refused`)).toBeInTheDocument();
      expect(within(incidents).queryByText(/not saved\. (Waiting for review|One of the incidents)/)).toBeNull();
      expect(screen.getByText('To be linked on save')).toBeInTheDocument();
    },
  );

  it("shows record.voided as the save's own error even with an incident link staged: it is about the arrest", async () => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'record.voided',
      title: 'Voided',
      detail: 'This arrest is void.',
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(firstSave());
    expect(await screen.findByText(/This arrest is void\./)).toBeInTheDocument();
    expect(screen.queryByText(/The incident links were not saved/)).toBeNull();
  });

  it("shows record.archived as the save's own error when no incident link was staged (the arrest itself)", async () => {
    saveAnswer = new ApiProblem(409, {
      status: 409,
      code: 'record.archived',
      title: 'Archived',
      detail: 'This arrest has been archived.',
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-9');
    await userEvent.click(firstSave());
    expect(await screen.findByText(/This arrest has been archived\./)).toBeInTheDocument();
    expect(screen.queryByText(/The incident links were not saved/)).toBeNull();
  });

  it("offers the shared narratives card's Add form only while the arrest is being edited", async () => {
    user = { userId: 'me', permissions: ['arrest.read', 'arrest.write', 'records.read', 'records.write'] };
    mount();
    const card = await screen.findByRole('region', { name: 'Narratives' });
    expect(
      await within(card).findByText(/No narratives on this arrest yet\. Press Modify to add one\./),
    ).toBeInTheDocument();
    expect(within(card).queryByRole('form', { name: 'Add a narrative' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(await within(card).findByRole('form', { name: 'Add a narrative' })).toBeInTheDocument();
  });

  it('keeps keyboard focus on the row a staging button changed, and announces it', async () => {
    record = { ...base, primaryIncidentId: incA, primaryIncidentNum: '26-000111' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(screen.getByRole('button', { name: 'Unlink 26-000222' }));
    // The row is gone (an unstaged add): focus goes to the search box, which stays.
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Link an incident' })).toHaveFocus());
    expect(screen.getByText('26-000222 will not be linked.')).toBeInTheDocument();
  });

  it('says beside "Saved" that an unlink was not sent because it became the primary', async () => {
    saved.length = 0;
    linkedIncidents = [
      {
        linkId: 'l1',
        incidentId: incA,
        incidentRecordNumber: 10011,
        incidentNum: '26-000111',
        arrestId: id,
        linkedAtUtc: '2026-11-20T20:31:00',
      },
      {
        linkId: 'l2',
        incidentId: incB,
        incidentRecordNumber: 10022,
        incidentNum: '26-000222',
        arrestId: id,
        linkedAtUtc: '2026-11-20T20:31:00',
      },
    ];
    record = { ...base, primaryIncidentId: incA };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.click(await screen.findByRole('button', { name: 'Unlink 26-000222' }));
    // Another user makes 26-000222 the primary before this save. This screen has not read the arrest again (no
    // refetch on focus yet): the save reads it, so the primary is not set back and the unlink is not sent.
    record = { ...base, primaryIncidentId: incB };
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ primaryIncidentId: incB, incidentIdsToRemove: [] });
    expect(await screen.findByText(/Saved, except one change/)).toBeInTheDocument();
  });

  it('gives an arrest with no linked name its arrestee', async () => {
    saved.length = 0;
    record = { ...base, nameId: null, suspectName: null, atTimeOfName: null };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), 'Roe');
    await screen.findByRole('option', { name: /Roe, Rick/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(screen.queryByText(/has no linked name/)).toBeNull();
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ nameId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', atTimeOfName: null });
  });

  it('asks why before changing an approved arrest report, and the reason opens the amendment (#501)', async () => {
    reviewAnswer = approvedReview(true);
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Change an approved report?' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Why are you changing it/ }), 'Correct the time.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Change the report' }));
    expect(await screen.findByText(/You are editing/)).toBeInTheDocument();
    expect(amendedWith).toEqual(['Correct the time.']);
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('arriving with ?modify=1 starts editing, as Modify does (the create hand-over, the classic address since B11b)', async () => {
    mount(undefined, true);
    expect(await screen.findByText(/You are editing/)).toBeInTheDocument();
    expect(amendedWith).toEqual([]);
  });

  it('arriving with ?modify=1 at an approved arrest report asks why first, and edits nothing until told', async () => {
    reviewAnswer = approvedReview(true);
    mount(undefined, true);
    expect(await screen.findByRole('dialog', { name: 'Change an approved report?' })).toBeInTheDocument();
    expect(screen.queryByText(/You are editing/)).toBeNull();
    expect(amendedWith).toEqual([]);
  });

  it('asks why when the plain lock is refused for an approved arrest report the screen did not know of', async () => {
    reviewAnswer = approvedReview(false);
    acquireAnswer = new ApiProblem(422, {
      status: 422,
      code: 'arrest.amendment.required',
      title: 'Amendment required',
      detail: 'This arrest report is approved. Say why you are changing it to start an amendment.',
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    expect(await screen.findByRole('dialog', { name: 'Change an approved report?' })).toBeInTheDocument();
    expect(amendedWith).toEqual([]);
  });

  it('offers to take over an arrest someone else holds, when the server says this user may', async () => {
    record = { ...base, isLocked: true, lockedByUserId: 'other' };
    acquireAnswer = new ApiProblem(409, {
      status: 409,
      code: 'record.locked',
      title: 'Locked',
      detail: 'Officer Diaz is editing this arrest. Try again when they release it.',
      lockedBy: { userId: 'other', displayName: 'Officer Diaz' },
      canTakeOver: true,
    });
    mount();
    expect(await screen.findByText(/Read only while Officer Diaz edits it/)).toBeInTheDocument();
    // Modify stays offered (#265): the server decides, and its refusal names the holder.
    await userEvent.click(screen.getByRole('button', { name: /^Modify/ }));
    expect(await screen.findByText('Could not lock the record')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Take over the lock/ })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Arrest number' })).toHaveAttribute('readonly');
  });

  it('leaves a save refused for the lock to the banner, keeping what was staged', async () => {
    saveAnswer = new ApiProblem(409, {
      status: 409,
      code: 'record.lock.lost',
      title: 'Lock lost',
      detail: 'You no longer hold the lock on this arrest.',
      takenOver: { userId: 'other', displayName: 'Officer Diaz', takenAt: '2026-11-26T20:00:00Z', reason: 'Court' },
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(firstSave());
    // The banner says who took the lock; the screen adds no error of its own.
    expect(await screen.findByText(/Court/)).toBeInTheDocument();
    expect(screen.queryByText('Could not save the arrest')).toBeNull();
    expect(screen.queryByText(/You are editing/)).toBeNull();
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
    // Read only now: the staged change is shown, but nothing offers to change it.
    expect(screen.queryByRole('button', { name: 'Unlink 26-000222' })).toBeNull();
  });

  it('unlinks a staged link someone else made meanwhile, rather than only dropping it', async () => {
    saved.length = 0;
    record = { ...base, primaryIncidentId: incA };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
    // Another user linked 26-000222 meanwhile: its row shows once, as linked.
    linkedIncidents = [
      ...linkedIncidents,
      {
        linkId: 'l2',
        incidentId: incB,
        incidentRecordNumber: 10022,
        incidentNum: '26-000222',
        arrestId: id,
        linkedAtUtc: '2026-11-20T20:31:00',
      },
    ];
    await act(() => client.invalidateQueries({ queryKey: ['arrests', 'detail', id, 'incidents'] }));
    await waitFor(() => expect(screen.queryByText('To be linked on save')).toBeNull());
    await userEvent.click(screen.getByRole('button', { name: 'Unlink 26-000222' }));
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ incidentIdsToAdd: [], incidentIdsToRemove: [incB] });
  });

  it('keeps focus on the row when it is made primary, or its unlink undone', async () => {
    linkedIncidents = [
      ...linkedIncidents,
      {
        linkId: 'l2',
        incidentId: incB,
        incidentRecordNumber: 10022,
        incidentNum: '26-000222',
        arrestId: id,
        linkedAtUtc: '2026-11-20T20:31:00',
      },
    ];
    record = { ...base, primaryIncidentId: incA };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const row = () => document.getElementById(`arrest-incident-${incB}`);
    await userEvent.click(await screen.findByRole('button', { name: 'Unlink 26-000222' }));
    await waitFor(() => expect(row()).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Undo unlink of 26-000222' }));
    await waitFor(() => expect(row()).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Make 26-000222 primary' }));
    await waitFor(() => expect(row()).toHaveFocus());
    expect(screen.getByText('26-000222 will be the primary incident on save.')).toBeInTheDocument();
  });

  it('clears a refusal for an incident under review once the links are staged again', async () => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'incident.review.pending',
      title: 'Incident under review',
      detail: "This report is waiting for review, so it can't be changed.",
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(firstSave());
    expect(await screen.findByText(/Waiting for review: 26-000222/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Unlink 26-000222' }));
    expect(screen.queryByText(/The incident links were not saved/)).toBeNull();
  });

  it("after a 204 that changed the arrestee, shows none of the previous person's details", async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(screen.getByRole('textbox', { name: /^Last name/ })).toHaveValue('Doe');
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), 'Roe');
    await screen.findByRole('option', { name: /Roe, Rick/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    // The save answered 204 (no arrest to read back): Doe's details are not left under Roe's name.
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Last name/ })).toHaveValue(''));
  });

  it('says so when the person chosen is already the arrestee', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    // The search finds the current arrestee (the name search mock answers "Doe" with them).
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), 'Doe');
    await screen.findByRole('option', { name: /Doe, John/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(await screen.findByText(/Doe, John is already the arrestee\./)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo the change of arrestee' })).toBeNull();
  });

  it('renews the lock when the user only searches and stages links', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    // A third of the lock's timeout has passed since it was taken: the next input renews it (useRecordLock).
    const start = Date.now();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(start + 250_000);
    try {
      const before = renewals;
      await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '2');
      await waitFor(() => expect(renewals).toBe(before + 1));
      // And staging alone, once another third has passed.
      clock.mockReturnValue(start + 500_000);
      await screen.findByRole('option', { name: /26-000222/ });
      await userEvent.keyboard('{ArrowDown}{Enter}');
      await waitFor(() => expect(renewals).toBe(before + 2));
    } finally {
      clock.mockRestore();
    }
  });

  it('keeps the name list closed for a held-back term, and never suggests adding the person', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(screen.getByRole('combobox', { name: 'Change the arrestee' })).toHaveAttribute(
      'placeholder',
      'Doe or Doe, J',
    );
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), '123-45-67');
    expect(screen.getByText(/never searched here/)).toBeInTheDocument();
    await new Promise((r) => setTimeout(r, 400));
    expect(screen.queryByRole('listbox')).toBeNull();
    expect(screen.queryByText(/No names match/)).toBeNull();
  });

  it('keeps back a name of more words than the server reads, and says so', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const box = screen.getByRole('combobox', { name: 'Change the arrestee' });
    await userEvent.type(box, 'Juan Carlos de la Cruz Garcia Lopez');
    expect(screen.getByText(/at most 6 words/)).toBeInTheDocument();
    await new Promise((r) => setTimeout(r, 400));
    expect(screen.queryByRole('listbox')).toBeNull();
    expect(screen.queryByText(/No names match/)).toBeNull();
  });

  it('drops staging a newer read made a no-op when the user releases', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the arrestee' }), 'Roe');
    await screen.findByRole('option', { name: /Roe, Rick/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    // Another user saves the same arrestee; the re-read arrives.
    record = { ...base, nameId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc', suspectName: 'Roe, Rick' };
    client.setQueryData(['arrests', 'detail', id], record);
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    await waitFor(() => expect(screen.queryByText(/You are editing/)).toBeNull());
    expect(screen.queryByText(/Replaces the arrestee on save/)).toBeNull();
    expect(screen.queryByText(/Will be copied from/)).toBeNull();
  });

  it('asks before a save that would leave out text typed in the charge box', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(await screen.findByRole('combobox', { name: 'Add a charge' }), 'x');
    await userEvent.click(firstSave());
    const asked = await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' });
    expect(asked).toHaveTextContent('“Add a charge”');
    expect(saved).toHaveLength(0);
    await userEvent.click(screen.getByRole('button', { name: 'Save without it' }));
    await waitFor(() => expect(saved).toHaveLength(1));
  });

  it('adds a charge and removes one, with undo, and sends both with the save', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.click(await screen.findByRole('button', { name: 'Remove Robbery, charge 1' }));
    expect(screen.getByText('To be removed on save')).toBeInTheDocument();
    await waitFor(() => expect(document.getElementById('arrest-charges-l1-charge')).toHaveFocus());
    // Its own number goes with it, and the save would not stop for it: said here.
    expect(screen.getByText('Robbery will be removed on save. A001 goes with this charge.')).toBeInTheDocument();
    expect(screen.getByText('A001 goes with this charge.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Undo removal of Robbery' }));
    await waitFor(() => expect(document.getElementById('arrest-charges-l1-charge')).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Remove Robbery, charge 1' }));
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'theft');
    await screen.findByRole('option', { name: /Theft/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(await screen.findByText('To be added on save')).toBeInTheDocument();
    // The server says it was in effect on the arrest date, whatever its raw dates say: no warning.
    await waitFor(() => expect(inEffectAsked).toContainEqual({ on: '2026-11-20', ids: ['c1', 'c2'] }));
    expect(screen.queryByText(/Not in effect/)).toBeNull();
    // The date changes and the server says it was not in effect then: it is marked, not refused.
    setDateTime('Arrested at', '2026-11-21T10:00');
    expect(await screen.findByText(/Not in effect on Nov 21, 2026/)).toBeInTheDocument();
    expect(screen.getAllByText(/Not in effect/)).toHaveLength(1);
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      charges: [{ chargeId: 'c2', lineId: null, counts: 1, offenseDate: null, familyViolence: null }],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
    });
  });

  it('puts a line’s error on the line, whether the screen or the server found it, and saves once it is corrected', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const counts = await screen.findByRole('textbox', { name: 'Counts' });
    await userEvent.clear(counts);
    await userEvent.type(counts, '0');
    await userEvent.click(firstSave());
    const link = await screen.findByRole('link', { name: 'Charge 1, Robbery, counts: Enter from 1 to 99 counts.' });
    expect(saved).toHaveLength(0);
    await userEvent.click(link);
    expect(counts).toHaveFocus();
    await userEvent.clear(counts);
    await userEvent.type(counts, '2');
    expect(screen.queryByText('Enter from 1 to 99 counts.')).toBeNull();
    saveAnswer = new ApiProblem(400, {
      status: 400,
      code: 'validation',
      detail: 'Refused by the server.',
      errors: { 'Charges[0].OffenseDate': ['Refused by the server.'], ArrestNum: ['Taken.'] },
    });
    await userEvent.click(firstSave());
    expect(
      await screen.findByRole('link', { name: 'Charge 1, Robbery, offense date: Refused by the server.' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Arrest number: Taken.' })).toBeInTheDocument();
    expect(screen.getByText('2 fields need attention')).toBeInTheDocument();
    saveAnswer = undefined;
    fireEvent.change(screen.getByLabelText('Offense date'), { target: { value: '2026-11-01' } });
    expect(screen.queryByText('Refused by the server.')).toBeNull();
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(2));
    expect(saved[1]).toMatchObject({
      charges: [{ chargeId: 'c1', lineId: 'l1', counts: 2, offenseDate: '2026-11-01', familyViolence: null }],
    });
  });

  it('does not send the list over charges someone else changed meanwhile: it is a version conflict', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    const counts = await screen.findByRole('textbox', { name: 'Counts' });
    await userEvent.type(counts, '{Backspace}4');
    savedLine = { counts: 7 };
    try {
      await userEvent.click(firstSave());
      expect(await screen.findByText('This arrest changed since you began editing')).toBeInTheDocument();
      expect(saved).toHaveLength(0);
      expect(screen.getByText('4 counts')).toBeInTheDocument();
    } finally {
      savedLine = { counts: 1 };
    }
  });

  it('warns about no charge when the in-effect check fails, and says the charges went unchecked', async () => {
    // On this date the server would call Robbery not in effect: only the failure keeps the warning off.
    record = { ...base, arrestedAt: '2026-11-21T14:30:00' };
    inEffectFails = true;
    try {
      mount();
      expect(await screen.findByText('Could not check the charges against the arrest date.')).toBeInTheDocument();
      expect(inEffectAsked).toContainEqual({ on: '2026-11-21', ids: ['c1'] });
      expect(screen.queryByText(/Not in effect/)).toBeNull();
    } finally {
      inEffectFails = false;
    }
  });

  it('marks a linked charge the server says was not in effect, and not once it is being removed', async () => {
    record = { ...base, arrestedAt: '2026-11-21T14:30:00' };
    mount();
    expect(await screen.findByText(/Not in effect on Nov 21, 2026/)).toBeInTheDocument();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.click(await screen.findByRole('button', { name: 'Remove Robbery, charge 1' }));
    expect(screen.getByText('To be removed on save')).toBeInTheDocument();
    expect(screen.queryByText(/Not in effect/)).toBeNull();
  });

  it('without charge.read there is no Charges section and the save sends no charge changes', async () => {
    saved.length = 0;
    user = { ...user, permissions: user.permissions.filter((p) => p !== 'charge.read') };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(screen.queryByRole('heading', { name: 'Charges' })).toBeNull();
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.type(number, '-2');
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ charges: null, chargeIdsToAdd: [], chargeIdsToRemove: [] });
  });

  it('changes the location in Modify, and otherwise sends it as the newest read has it', async () => {
    saved.length = 0;
    record = { ...base, locationId: locA };
    user = { ...user, permissions: [...user.permissions, 'location.read'] };
    mount();
    expect(await screen.findByRole('link', { name: '100 Main St' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the location' }), 'Elm');
    await screen.findByRole('option', { name: /200 Elm St/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ locationId: locB });
  });

  it('keeps a location another user set meanwhile when this user did not change it', async () => {
    saved.length = 0;
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('textbox', { name: 'Arrest number' }), '-2');
    record = { ...base, locationId: locA };
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ locationId: locA, arrestNum: 'AR-1-2' });
  });

  it('says a just-created arrest was created, names the incidents it could not link, and stages what was not saved', async () => {
    saved.length = 0;
    savedLine = undefined;
    onTestFinished(() => {
      savedLine = { counts: 1 };
    });
    const theft = { id: 'c2', offenseName: 'Theft', isActive: true, isCitationEligible: false };
    mount((c) =>
      handOver(c, id, {
        recordNumber: 30001,
        dropped: [{ id: incB, recordNumber: 10022, incidentNum: '26-000222' }],
        unsaved: {
          arrestTypeId: 'type-1',
          charges: addCharge([], theft, '').lines,
          problem: new ApiProblem(400, { status: 400, code: 'validation', title: 'Invalid', detail: 'Refused.' }),
        },
      }),
    );
    expect(
      await screen.findByText(
        /Arrest #30001 created\. Not linked, because they were not found in your agency: 26-000222\./,
      ),
    ).toBeInTheDocument();
    expect(screen.getByText(/was created, but its arrest type and charges are not saved yet/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    expect(await screen.findByText('To be added on save')).toBeInTheDocument();
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ arrestTypeId: 'type-1', charges: [{ chargeId: 'c2', counts: 1 }] });
  });

  it('leads to where the person went when that was not saved, and stops saying so once it is', async () => {
    mount((c) =>
      handOver(c, id, {
        recordNumber: 30001,
        dropped: [],
        unsavedCustody: {
          answer: 'CitedAndReleased',
          facilityId: '',
          processingOfficeId: '',
          juvenileFacilityId: '',
          placeName: '',
          problem: new Error('offline'),
        },
      }),
    );
    const link = await screen.findByRole('link', { name: 'Save it under Custody' });
    // Not followed: a change of the address would ask to throw away what the custody form holds.
    expect(fireEvent.click(link)).toBe(false);
    expect(screen.getByRole('heading', { name: 'Custody' })).toHaveFocus();
    await userEvent.click(await screen.findByRole('button', { name: 'Save the custody record' }));
    expect(await screen.findByText('The custody record is saved.')).toBeInTheDocument();
    expect(screen.queryByText(/Where the person went is not saved yet/)).toBeNull();
  });
});

/** An approved arrest report's review read, saying whether Modify asks why (#501). */
function approvedReview(modifyNeedsAmendment: boolean) {
  return {
    arrestId: id,
    approvalRequired: true,
    approvalMode: 'Supervisor',
    amendmentMode: 'Audited',
    reviewStatus: 'Approved',
    reviewStatusLabel: 'Approved',
    pendingReviewId: null,
    approvedAtUtc: '2026-11-21T15:00:00Z',
    approvedByName: 'Sgt. Ruiz',
    approvalWasSelf: false,
    history: [],
    amendments: [],
    changedAfterApproval: false,
    actions: {
      canSubmit: false,
      canApproveNow: false,
      canApprove: false,
      canReturn: false,
      canWithdraw: false,
      isAuthor: true,
      openNeedsApproval: false,
      closeNeedsApproval: false,
      modifyNeedsAmendment,
      canAmend: modifyNeedsAmendment,
      cannotAmendReason: null,
    },
  };
}
