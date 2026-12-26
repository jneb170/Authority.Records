// The case page, read only, with the router and the API replaced: the summary and sections from the case, the
// approval banner's separation-of-duties sentence, the incident still cleared exceptionally on a reopened case, the
// Close step's exceptional clearance once the incident is read, the arrests card withheld for a reader who cannot read
// arrests, packet buttons only where the server would build the packet, and an unknown case as "Page not found".
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CaseDetail, CaseFilings } from './api';
import { caseDetail, filings } from './fixtures';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      narrativeLockTimeoutSeconds: 600,
      hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
    },
    error: null,
  }),
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
// The files card is the shared section's, tested on its own (components/AttachmentsSection.test.tsx).
vi.mock('../../components/AttachmentsSection', () => ({
  AttachmentsSection: ({ owner }: { owner: { route: string; isEditing: boolean } }) => (
    <p>
      Files of the {owner.route}, {owner.isEditing ? 'changeable' : 'read only'}
    </p>
  ),
}));
// The restrictions line is the shared panel's, tested on its own (components/RestrictionsPanel.test.tsx).
vi.mock('../../components/RestrictionsPanel', () => ({
  RestrictionsPanel: (props: object) => <span data-testid="restrictions">{JSON.stringify(props)}</span>,
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));

let detail: CaseDetail | Error = caseDetail();
let theFilings: CaseFilings = filings();
// Which packet each button would print: (filing, disclosure), recorded as the buttons are drawn.
let packetCalls: [string, number | undefined][] = [];
// The same of each ZIP button.
let bundleCalls: [string, number][] = [];
// False for a reader who sees the case only through the unit it is assigned to: the incident is not found for them.
let incidentFound = true;
// How many times the page asked for the incident (each ask of a hidden one is a refused attempt in the access trail).
let incidentAsked = 0;
// The incident's state as the API answers it: whether its exceptional clearance may still change.
let incidentState: { status: string; isVoided?: boolean; isDeleted?: boolean } = { status: 'Open' };
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  printFilingPacket: (filingId: string, disclosureNumber?: number) => {
    packetCalls.push([filingId, disclosureNumber]);
    return () => new Promise(() => {});
  },
  downloadFilingBundle: (filingId: string, disclosureNumber: number) => {
    bundleCalls.push([filingId, disclosureNumber]);
    return () => new Promise(() => {});
  },
  caseQuery: (id: string) => ({
    queryKey: ['cases', 'detail', id],
    queryFn: () => (detail instanceof Error ? Promise.reject(detail) : Promise.resolve(detail)),
  }),
  caseFilingsQuery: (id: string) => ({
    queryKey: ['cases', 'detail', id, 'filings'],
    queryFn: () => Promise.resolve(theFilings),
  }),
  incidentByNumberQuery: (n: number) => ({
    queryKey: ['incidents', 'by-number', n],
    queryFn: () => {
      incidentAsked += 1;
      return incidentFound
        ? Promise.resolve({
            id: 'i1',
            recordNumber: n,
            locationId: isLocated ? 'loc1' : null,
            ...incidentState,
            details: { incidentNum: '26-004101' },
          })
        : Promise.reject(new Error('Not found'));
    },
  }),
}));
// What the header reads of the report (roadmap 4.13), and how often each was asked for.
let isLocated = false;
const reportAsked: string[] = [];
vi.mock('../incidents/people', async (original) => ({
  ...(await original<typeof import('../incidents/people')>()),
  incidentPersonsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'persons'],
    queryFn: () => {
      reportAsked.push('people');
      return Promise.resolve({
        people: [
          {
            involvementId: 'inv1',
            nameId: 'n9',
            roleValue: 'Victim',
            nameWithheld: true,
            pseudonym: null,
            snapshot: null,
          },
        ],
        arrestees: [],
      });
    },
  }),
}));
vi.mock('../incidents/nibrs/api', async (original) => ({
  ...(await original<typeof import('../incidents/nibrs/api')>()),
  incidentNibrsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'nibrs'],
    queryFn: () => {
      reportAsked.push('nibrs');
      return Promise.resolve({ victims: [], offenders: [], arrestees: [] });
    },
  }),
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  locationQuery: (id: string) => ({
    queryKey: ['locations', 'detail', id],
    queryFn: () => {
      reportAsked.push('location');
      return Promise.resolve({ id, streetLine: '100 Main St', city: 'Plano', zip: '75074' });
    },
  }),
}));
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: () => Promise.resolve([]),
}));

const { CaseScreen } = await import('./CaseScreen');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <CaseScreen id="c1" />
    </QueryClientProvider>,
  );
}

const reader = ['case.read', 'incident.read', 'records.read'];

beforeEach(() => {
  permissions = reader;
  detail = caseDetail();
  theFilings = filings();
  incidentFound = true;
  incidentAsked = 0;
  incidentState = { status: 'Open' };
  isLocated = false;
  reportAsked.length = 0;
});

describe('the case page', () => {
  it('shows its incident’s restrictions, never to a reader the incident is hidden from', async () => {
    const shown = mount();
    expect(JSON.parse((await screen.findByTestId('restrictions')).textContent)).toEqual({
      type: 'incidents',
      id: caseDetail().summary.incidentId,
      noun: 'incident',
      recordKey: ['cases', 'detail', caseDetail().summary.id],
      onAnotherPage: true,
    });
    shown.unmount();

    detail = { ...caseDetail(), incidentHidden: true };
    mount();
    expect(await screen.findByRole('heading', { level: 1, name: /^Case 26-004101 / })).toBeInTheDocument();
    expect(screen.queryByTestId('restrictions')).toBeNull();
  });

  it('shows the case in the classic order, with its solvability factors by label', async () => {
    detail = caseDetail(
      {
        solvability: {
          current: {
            id: 's1',
            factors: ['SuspectNamed'],
            score: 1,
            assessedOnUtc: '2026-11-21T10:00:00',
            assessedByUserId: 'u1',
            assessedByName: 'Dana Whitfield',
          },
          earlier: [],
          suggested: null,
          suggestionReasons: null,
          weights: {},
          isWeighted: false,
          maxScore: 10,
          threshold: 0,
          reportedByUserId: null,
        },
      },
      { status: 'Active', primaryInvestigatorUserId: 'u1', primaryInvestigatorName: 'Dana Whitfield' },
    );
    const { container } = mount();
    expect(await screen.findByRole('heading', { level: 1, name: /^Case 26-004101 / })).toBeInTheDocument();
    await screen.findByRole('heading', { name: 'Arrests on the incident' });
    const headings = screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);
    expect(headings).toEqual([
      'Solvability',
      'Tasks',
      'Activity log',
      'Report and supplements',
      'Case attachments',
      'Arrests on the incident',
      'Prosecutor filing',
      'History',
    ]);
    // A reader who does not work the case sees its files but is offered no change (A12).
    expect(screen.getByText('Files of the cases, read only')).toBeInTheDocument();
    const factors = screen.getByRole('list', { name: 'Solvability factors' });
    expect(within(factors).getByText('Suspect named').closest('li')?.textContent).toMatch(/^Yes/);
    expect(within(factors).getByText('A witness to the offense').closest('li')?.textContent).toMatch(/^No/);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says who, what, when and where at the top, from the report where the reader may open it', async () => {
    isLocated = true;
    permissions = [...reader, 'location.read'];
    detail = caseDetail({}, { topOffense: 'BURGLARY OF BUILDING' });
    const { container } = mount();
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Case 26-004101 BURGLARY OF BUILDING' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('100 Main St')).toBeInTheDocument();
    expect(await screen.findByText('Name withheld')).toBeInTheDocument();
    expect([...reportAsked].sort()).toEqual(['location', 'nibrs', 'people']);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks nothing of a deleted report’s people or place', async () => {
    isLocated = true;
    permissions = [...reader, 'location.read'];
    incidentState = { status: 'Open', isDeleted: true };
    mount();
    await screen.findByText('Report status: Open');
    expect(reportAsked).toEqual([]);
    expect(screen.queryByText('Where')).toBeNull();
  });

  it('puts a request that waits or was returned above who, what, when and where', async () => {
    detail = caseDetail({
      approval: {
        pending: {
          kind: 'Close',
          dispositionLabel: 'Unfounded',
          requestedAtUtc: '2026-11-26T10:00:00',
          reason: 'Done',
        },
        returned: null,
        selfApprovalAllowed: false,
      } as never,
    });
    const { container } = mount();
    const banner = await screen.findByRole('region', { name: 'Waiting for approval' });
    const cells = container.querySelector('[data-record-summary]') as Element;
    expect(banner.compareDocumentPosition(cells) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('tells a supervisor who works the case that another supervisor approves it', async () => {
    permissions = [...reader, 'case.supervise'];
    detail = caseDetail(
      {
        approval: {
          pending: {
            id: 'r1',
            kind: 'Close',
            disposition: 'Unfounded',
            dispositionLabel: 'Unfounded',
            reason: 'No crime occurred.',
            requestedByUserId: 'me',
            requestedByName: 'Me Myself',
            requestedAtUtc: '2026-11-26T10:00:00',
            outcome: 'Pending',
            decidedByUserId: null,
            decidedByName: null,
            decidedAtUtc: null,
            decisionNote: null,
          },
          returned: null,
          selfApprovalAllowed: false,
        },
      },
      { status: 'Active', primaryInvestigatorUserId: 'me' },
    );
    mount();
    expect(await screen.findByText('Me Myself asked to close this case: Unfounded')).toBeInTheDocument();
    expect(screen.getByText('You work this case, so another supervisor approves it.')).toBeInTheDocument();
  });

  it('tells a supervisor who cannot read arrests why a closure as "Cleared by arrest" is not theirs to approve', async () => {
    permissions = [...reader, 'case.work', 'case.supervise'];
    detail = caseDetail(
      {
        approval: {
          pending: {
            id: 'r1',
            kind: 'Close',
            disposition: 'ClearedByArrest',
            dispositionLabel: 'Cleared by arrest',
            reason: 'Arrested on the warrant.',
            requestedByUserId: 'inv',
            requestedByName: 'Dana Whitfield',
            requestedAtUtc: '2026-11-26T10:00:00',
            outcome: 'Pending',
            decidedByUserId: null,
            decidedByName: null,
            decidedAtUtc: null,
            decisionNote: null,
          },
          returned: null,
          selfApprovalAllowed: false,
        },
      },
      { status: 'Active', primaryInvestigatorUserId: 'inv' },
    );
    const view = mount();
    expect(
      await screen.findByText(
        '"Cleared by arrest" depends on the incident\'s arrests, which you cannot see, so a supervisor who can see them approves it. You can return the request.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve closure' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Return request' })).toBeInTheDocument();
    view.unmount();

    permissions = [...reader, 'case.work', 'case.supervise', 'arrest.read'];
    mount();
    expect(await screen.findByRole('button', { name: 'Approve closure' })).toBeInTheDocument();
    expect(screen.queryByText(/which you cannot see/)).toBeNull();
  });

  it('says nothing of separation of duties where the agency lets investigators approve their own', async () => {
    permissions = [...reader, 'case.supervise'];
    const base = caseDetail({}, { primaryInvestigatorUserId: 'me' });
    detail = {
      ...base,
      approval: {
        pending: {
          id: 'r1',
          kind: 'Suspend',
          disposition: 'LeadsExhausted',
          dispositionLabel: 'Leads exhausted',
          reason: 'Nothing left.',
          requestedByUserId: 'me',
          requestedByName: 'Me Myself',
          requestedAtUtc: '2026-11-26T10:00:00',
          outcome: 'Pending',
          decidedByUserId: null,
          decidedByName: null,
          decidedAtUtc: null,
          decisionNote: null,
        },
        returned: null,
        selfApprovalAllowed: true,
      },
    };
    mount();
    await screen.findByText('Me Myself asked to suspend this case: Leads exhausted');
    expect(screen.queryByText(/another supervisor approves it/)).not.toBeInTheDocument();
  });

  it('never asks for the incident of a case the reader sees only through its unit, nor offers what needs it', async () => {
    // The server says so (incidentHidden): asking would be a refused attempt at a restricted record in the access trail.
    incidentFound = false;
    detail = caseDetail({ incidentHidden: true }, { primaryInvestigatorUserId: 'me' });
    theFilings = filings({ filings: [] });
    permissions = [...reader, 'case.work', 'case.supervise', 'name.read', 'location.read'];
    mount();
    expect(await screen.findByRole('heading', { level: 1, name: /^Case 26-004101 / })).toBeInTheDocument();
    await screen.findByRole('heading', { name: 'Prosecutor filing' });
    expect(incidentAsked).toBe(0);
    // Nor for its people or its place, which the header says are not shown rather than none.
    expect(reportAsked).toEqual([]);
    expect(screen.getAllByText('The report is not shown to you')).toHaveLength(2);
    expect(screen.queryByRole('heading', { name: 'Report and supplements' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Incident/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Open in the classic view' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /packet/i })).not.toBeInTheDocument();
  });

  it('leaves the arrests card out for a reader who cannot read arrests, and says nothing of them', async () => {
    theFilings = filings({ arrests: null });
    mount();
    await screen.findByRole('heading', { name: 'Prosecutor filing' });
    await screen.findByText('Not filed with a prosecutor.');
    expect(screen.queryByRole('heading', { name: 'Arrests on the incident' })).not.toBeInTheDocument();
    expect(screen.queryByText(/arrests? (is|are) linked/)).not.toBeInTheDocument();
  });

  it('names the arrests linked with no filing when the reader can read them', async () => {
    theFilings = filings({
      arrests: [
        {
          arrestId: 'a1',
          recordNumber: 9,
          arrestNum: 'A-9',
          arrestedAtUtc: '2026-11-20T18:00:00',
          nameId: 'n1',
          name: 'Reyes, Ana',
          charges: [],
        },
      ],
    });
    mount();
    expect(await screen.findByText(/An arrest is linked to the incident with no filing/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Arrest A-9' })).toBeInTheDocument();
  });

  it('offers a packet only where the server would build it', async () => {
    const draft = {
      id: 'f1',
      number: 1,
      status: 'Draft',
      statusLabel: 'Draft',
      defendantNameId: 'n1',
      defendantName: 'Reyes, Ana',
      arrestId: null,
      arrestNum: null,
      arrestedAtUtc: null,
      prosecutorOfficeId: 'o1',
      prosecutorOffice: 'County Attorney',
      custodyStatus: 'OnBond',
      custodyLabel: 'Released on bond',
      daysInCustody: null,
      isInCustodyOverdue: null,
      refilesNumber: null,
      refiledByNumber: null,
      draftedAtUtc: '2026-11-22T10:00:00',
      draftedByName: 'Dana Whitfield',
      filedAtUtc: null,
      filedByName: null,
      methodLabel: null,
      prosecutorCaseNumber: null,
      decidedAtUtc: null,
      decidedByName: null,
      declineReason: null,
      declineReasonLabel: null,
      decisionNote: null,
      charges: [],
      acceptedCharges: [],
      checklist: [],
      disclosures: [],
      undisclosed: [],
      disclosableCount: 0,
      withheldFileCount: 0,
      notSent: ['1 file of arrest 26-000122'],
    } as unknown as CaseFilings['filings'][number];
    const filed = {
      ...draft,
      id: 'f2',
      number: 2,
      status: 'Filed',
      statusLabel: 'Filed',
      notSent: [],
      disclosures: [
        {
          number: 1,
          isSupplemental: false,
          disclosedAtUtc: '2026-11-23T10:00:00',
          itemCount: 3,
          fileCount: 0,
          certifiedByName: 'Dana Whitfield',
        },
        {
          number: 2,
          isSupplemental: true,
          disclosedAtUtc: '2026-11-24T10:00:00',
          itemCount: 2,
          fileCount: 2,
          certifiedByName: 'Dana Whitfield',
        },
      ],
    } as unknown as CaseFilings['filings'][number];
    theFilings = filings({ filings: [draft, filed] });

    // Without the reads building a packet needs.
    permissions = [...reader, 'case.work'];
    const first = mount();
    await screen.findByText('Filing 1');
    expect(screen.queryByRole('button', { name: /packet/i })).not.toBeInTheDocument();
    first.unmount();

    // With them, but not the case's investigator nor a supervisor: the server refuses (CaseCommandSupport).
    permissions = [...reader, 'case.work', 'name.read', 'location.read'];
    const second = mount();
    await screen.findByText('Filing 1');
    expect(screen.queryByRole('button', { name: /packet|ZIP/i })).not.toBeInTheDocument();
    second.unmount();

    // The case's investigator: the draft's preview and the disclosure sent, each its own packet.
    detail = caseDetail({}, { primaryInvestigatorUserId: 'me' });
    [packetCalls, bundleCalls] = [[], []];
    const third = mount();
    expect(await screen.findByRole('button', { name: 'Preview packet (PDF)' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Filing packet (PDF)' })).toBeInTheDocument();
    expect(packetCalls).toContainEqual(['f1', undefined]);
    expect(packetCalls).toContainEqual(['f2', 1]);

    // The files a disclosure sent come with its packet; one that sent none has only the packet (roadmap 1.8, D26).
    expect(screen.getByRole('button', { name: 'Disclosure 2 with 2 files (ZIP)' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Filing packet with/ })).not.toBeInTheDocument();
    expect(new Set(bundleCalls.map(([, number]) => number))).toEqual(new Set([2]));
    expect(screen.queryByText(/may name a protected victim/)).not.toBeInTheDocument();
    // What a draft holds back is said on its form, before the officer certifies.
    expect(screen.queryByText('Held back from this filing')).not.toBeInTheDocument();
    third.unmount();

    // Of one the prosecutor has it is said here: a file held back since makes no disclosure by itself, so no form opens to say it.
    theFilings = filings({
      filings: [
        { ...filed, notSent: ['1 file of arrest 26-000123', 'a record that I cannot read, with its narratives and files'] },
      ],
    });
    const fourth = mount();
    const heldBack = (await screen.findByText('Held back from this filing')).parentElement;
    expect(heldBack).toHaveTextContent(
      'Held back from this filing1 file of arrest 26-000123A record that you cannot read, with its narratives and filesA disclosure from here leaves it out. If any of it must be disclosed, arrange it with the records office.',
    );
    expect(screen.queryByRole('button', { name: /Disclose to prosecutor/ })).not.toBeInTheDocument();
    fourth.unmount();

    // A user who may not see a protected victim's name is told whose copy the prosecutor needs.
    theFilings = filings({ filings: [{ ...filed, withheldFileCount: 1 }] });
    mount();
    expect(
      await screen.findByText(
        /1 file on this case may name a protected victim, so your copy leaves it out\. Somebody who may see/,
      ),
    ).toBeInTheDocument();
  });

  it('is "Page not found" for a case the user cannot see', async () => {
    detail = new ApiProblem(404, { code: 'not-found', title: 'Not found' });
    mount();
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  });
});

describe('the exceptional clearance on the case page', () => {
  const clearance = {
    code: 'B',
    date: '2026-11-20',
    label: 'B = Prosecution Declined (by the prosecutor for a reason other than lack of probable cause)',
  };
  const stillCleared = () => screen.findByRole('region', { name: 'Incident still cleared' });

  it('says the incident is still cleared on a reopened case, and links a holder to where it is removed', async () => {
    permissions = [...reader, 'incident.clear'];
    detail = caseDetail({ incidentClearance: clearance }, { status: 'Active', primaryInvestigatorUserId: 'u1' });
    const { container } = mount();
    const banner = await stillCleared();
    expect(banner).toHaveTextContent(
      `The incident is cleared exceptionally (${clearance.label}, on Nov 20, 2026) while this case is open; reopening a case does not remove it.`,
    );
    expect(await within(banner).findByRole('link', { name: "incident's NIBRS section" })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('tells a reader without incident.clear who removes it, and says when it no longer can be', async () => {
    detail = caseDetail({ incidentClearance: clearance }, { status: 'Unassigned' });
    const view = mount();
    expect(await stillCleared()).toHaveTextContent(
      "A holder of the clearance permission can remove it in the incident's NIBRS section.",
    );
    view.unmount();

    permissions = [...reader, 'incident.clear'];
    incidentState = { status: 'Archived' };
    mount();
    const banner = await stillCleared();
    expect(
      await within(banner).findByText('The incident is archived, so its clearance can no longer be changed.'),
    ).toBeInTheDocument();
    expect(within(banner).queryByRole('link')).toBeNull();
  });

  it('says nothing of it on a closed or suspended case, where it belongs', async () => {
    for (const status of ['Closed', 'Suspended']) {
      detail = caseDetail({ incidentClearance: clearance }, { status, disposition: 'ClearedExceptionally' });
      const view = mount();
      await screen.findByRole('heading', { level: 1, name: /^Case 26-004101 / });
      expect(screen.queryByRole('region', { name: 'Incident still cleared' })).toBeNull();
      view.unmount();
    }
  });

  it('tells a supervisor without incident.clear why a request that clears the incident is not theirs to approve', async () => {
    const waiting = (over: Partial<CaseDetail> = {}) =>
      caseDetail(
        {
          approval: {
            pending: {
              id: 'r1',
              kind: 'Close',
              disposition: 'ClearedExceptionally',
              dispositionLabel: 'Cleared by exceptional means',
              exceptionalClearanceCode: 'B',
              exceptionalClearanceLabel: clearance.label,
              exceptionalClearanceDate: '2026-11-20',
              reason: 'The DA declined.',
              requestedByUserId: 'inv',
              requestedByName: 'Dana Whitfield',
              requestedAtUtc: '2026-11-26T10:00:00',
              outcome: 'Pending',
              decidedByUserId: null,
              decidedByName: null,
              decidedAtUtc: null,
              decisionNote: null,
            },
            returned: null,
            selfApprovalAllowed: false,
          },
          ...over,
        },
        { status: 'Active', primaryInvestigatorUserId: 'inv' },
      );
    permissions = [...reader, 'case.work', 'case.supervise'];
    detail = waiting();
    const view = mount();
    expect(await screen.findByText(`Exceptional clearance: ${clearance.label}, Nov 20, 2026`)).toBeInTheDocument();
    expect(
      screen.getByText('Approving it needs the clearance permission, which your role does not hold.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve closure' })).toBeNull();
    view.unmount();

    permissions = [...reader, 'case.work', 'case.supervise', 'incident.clear'];
    const holder = mount();
    expect(await screen.findByRole('button', { name: 'Approve closure' })).toBeInTheDocument();
    expect(screen.queryByText(/Approving it needs the clearance permission/)).toBeNull();
    holder.unmount();

    // A holder who sees the case only through its unit: the approval clears an incident hidden from them.
    detail = waiting({ incidentHidden: true });
    mount();
    expect(
      await screen.findByText(
        'Approving it clears the incident, which is restricted from you, so a supervisor who may see it approves it.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve closure' })).toBeNull();
  });

  it('is offered on the Close step once the incident is read and its clearance may still change, with no classic view', async () => {
    permissions = [...reader, 'case.work', 'case.supervise', 'incident.clear'];
    detail = caseDetail({}, { status: 'Active', primaryInvestigatorUserId: 'u1' });
    const u = userEvent.setup();
    const view = mount();
    await screen.findByRole('heading', { level: 1, name: /^Case 26-004101 / });
    // The classic page is removed (classic retirement B17): the header no longer links to it.
    expect(screen.queryByRole('link', { name: /classic view/ })).toBeNull();
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    expect(await screen.findByRole('option', { name: 'Cleared by exceptional means' })).toBeInTheDocument();
    view.unmount();

    incidentState = { status: 'Open', isVoided: true };
    mount();
    // The incident is read before the step opens, so the choice is left out for its state, not for want of it.
    await screen.findByText('Report status: Open');
    await u.click(screen.getByRole('button', { name: 'Close case' }));
    await u.click(screen.getByRole('button', { name: /Disposition/ }));
    expect(await screen.findByRole('option', { name: 'Unfounded' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Cleared by exceptional means' })).toBeNull();
  });
});
