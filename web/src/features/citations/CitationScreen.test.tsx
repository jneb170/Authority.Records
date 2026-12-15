// The citation record mounted with its record and the agency settings as fixtures: the router, the session and the API
// are replaced, so this checks what the screen shows from what the API returns: the issue checklist in the server's
// words, and no section for a record type the user cannot read.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { Citation, CitationCorrection, IssueCheck } from './api';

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
  citationCorrectionReasonRequired: true,
  hasStateCitationForm: false,
};
const id = 'cccc0000-0000-4000-8000-000000000001';
let user = { userId: 'me', permissions: ['citation.read', 'picklist.read'] };
let record: Partial<Citation>;
let check: IssueCheck;
let readError: unknown;
let corrections: CitationCorrection[] = [];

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
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  locationQuery: (locationId: string) => ({
    queryKey: ['locations', 'detail', locationId],
    queryFn: () => Promise.resolve({ id: locationId, recordNumber: 50001, streetNumber: '100', streetName: 'Main St' }),
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  citationQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid],
    queryFn: () => (readError ? Promise.reject(readError) : Promise.resolve(record)),
  }),
  issueCheckQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'issue-check'],
    queryFn: () => Promise.resolve(check),
  }),
  citationChargesQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'charges'],
    queryFn: () =>
      Promise.resolve([
        {
          chargeId: 'ch1',
          offenseName: 'Speeding',
          levelLabel: 'Class C',
          statuteLabel: 'TC 545.351',
          dpsOffenseCode: null,
          nibrsLabel: null,
          isActive: true,
          isCitationEligible: true,
          linkedAtUtc: '2026-11-20T20:31:00',
        },
      ]),
  }),
  citationIncidentsQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'incidents'],
    queryFn: () =>
      Promise.resolve([
        {
          linkId: 'l1',
          incidentId: 'iiii0000-0000-4000-8000-000000000001',
          incidentNum: '26-000123',
          incidentRecordNumber: 10123,
          citationId: cid,
          linkedAtUtc: '2026-11-20T20:31:00',
        },
      ]),
  }),
  citationCorrectionsQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'corrections'],
    queryFn: () => Promise.resolve(corrections),
  }),
  citationNarrativesQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'narratives'],
    queryFn: () => Promise.resolve([]),
  }),
  displayNamesQuery: () => ({ queryKey: ['users', 'display-names'], queryFn: () => Promise.resolve({}) }),
  picklistLabelsQuery: () => ({
    queryKey: ['picklists', 'labels'],
    queryFn: () => Promise.resolve({ court1: 'Municipal Court', sex1: 'Female' }),
  }),
}));

const { CitationScreen } = await import('./CitationScreen');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <CitationScreen id={id} />
    </QueryClientProvider>,
  );
}

const pending: Partial<Citation> = {
  id,
  recordNumber: 40001,
  version: '3',
  citationNum: 'TX-0001',
  description: 'Speeding',
  issueDate: '2026-11-20T14:05:00',
  issuedAtZone: 'America/Chicago',
  issuedAtTimeUnknown: false,
  isIssued: false,
  isLocked: false,
  courtId: 'court1',
  locationId: 'llll0000-0000-4000-8000-000000000001',
  defendantName: 'Reyes, Ana',
  defendantNameId: 'nnnn0000-0000-4000-8000-000000000001',
  defendantNameRecordNumber: 20001,
  createdBy: 'me',
  createdAtUtc: '2026-11-20T20:05:00',
  updatedAtUtc: '2026-11-20T20:05:00',
  atTimeOfName: {
    sourceNameId: 'nnnn0000-0000-4000-8000-000000000001',
    sourceNameRecordNumber: 20001,
    nameType: 'Person',
    lastOrBusinessName: 'Reyes',
    firstName: 'Ana',
    sexId: 'sex1',
    socialSecurityNumber: '***-**-1234',
    isCitizen: true,
  },
  offenseDetails: {
    courtAppearanceDateTime: '2026-12-15T09:00:00',
    primaryViolationDescription: 'Speeding 15 over',
    defendantDemandedEarlierHearing: false,
  },
  courtAppearanceZone: 'America/Chicago',
  vehicle: { plateNumber: 'ABC1234', make: 'Ford', isCommercial: false, carriesHazardousMaterial: false },
  violationFlags: [],
};

describe('the citation record', () => {
  beforeEach(() => {
    user = { userId: 'me', permissions: ['citation.read', 'picklist.read'] };
    record = pending;
    check = { problems: [], warnings: [] };
    readError = undefined;
    corrections = [];
    settings.hasStateCitationForm = false;
  });

  it('links to the state’s printed citation in both sizes, in a new tab, only where the state has one', async () => {
    const view = mount();
    await screen.findByRole('heading', { level: 1, name: 'Citation TX-0001' });
    expect(screen.queryByRole('link', { name: /^Print citation/ })).toBeNull();
    view.unmount();
    settings.hasStateCitationForm = true;
    const { container } = mount();
    const letter = await screen.findByRole('link', { name: /^Print citation \(letter\)\s*\(opens in a new tab\)$/ });
    const thermal = screen.getByRole('link', { name: /^Print citation \(4-inch\)\s*\(opens in a new tab\)$/ });
    expect(letter).toHaveAttribute('href', '/citations/40001/texas-print?size=letter');
    expect(thermal).toHaveAttribute('href', '/citations/40001/texas-print?size=4');
    for (const link of [letter, thermal]) {
      expect(link).toHaveAttribute('target', '_blank');
      expect(link.getAttribute('rel')).toContain('noopener');
    }
    // Never the PDF itself: each load of it is a logged print.
    expect(container.querySelector('a[href*="texas-pdf"]')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows the citation as written, the snapshot as cited, and the SSN as masked by the server', async () => {
    const { container } = mount();
    expect(await screen.findByRole('heading', { level: 1, name: 'Citation TX-0001' })).toBeInTheDocument();
    const defendant = screen.getByRole('region', { name: 'Defendant at the time of the citation' });
    expect(within(defendant).getByText('Reyes')).toBeInTheDocument();
    expect(within(defendant).getByText('***-**-1234')).toBeInTheDocument();
    expect(await screen.findByText('Municipal Court')).toBeInTheDocument();
    expect(screen.getByText('Ready to issue.')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('renders no section for a record type the user cannot read, never "none"', async () => {
    mount();
    await screen.findByText('Ready to issue.');
    expect(screen.queryByRole('region', { name: 'Place' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Charges' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Incidents' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Narratives' })).not.toBeInTheDocument();
    expect(screen.queryByText(/Name record/)).not.toBeInTheDocument();
  });

  it('shows the place, charges, incidents and the name link with the permissions for them', async () => {
    user = {
      userId: 'me',
      permissions: ['citation.read', 'location.read', 'charge.read', 'incident.read', 'name.read'],
    };
    mount();
    expect(await screen.findByText('Speeding', { selector: 'span' })).toBeInTheDocument();
    expect(await screen.findByText('26-000123')).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Place' })).toBeInTheDocument();
    expect(screen.getByText('Name record #20001')).toBeInTheDocument();
  });

  it('lists what a pending citation still needs, in the server words', async () => {
    check = {
      problems: [{ code: 'citation.issue.court-date', message: 'Set the court appearance date.' }],
      warnings: [{ code: 'citation.issue.earlier-hearing', message: 'The appearance is sooner than usual.' }],
    };
    mount();
    expect(await screen.findByText('Before this citation can be issued:')).toBeInTheDocument();
    expect(screen.getByText('Set the court appearance date.')).toBeInTheDocument();
    expect(screen.getByText('The appearance is sooner than usual.')).toBeInTheDocument();
    expect(screen.queryByText('Ready to issue.')).not.toBeInTheDocument();
  });

  it('links each item the screen knows to the field that supplies it, and shows one it does not know as text', async () => {
    check = {
      problems: [
        { code: 'DefendantName', message: "Defendant's name" },
        { code: 'SomethingNew', message: 'Something new' },
      ],
      warnings: [],
    };
    mount();
    const link = await screen.findByRole('link', { name: "Defendant's name" });
    // Not editing: the defendant card's heading is where the name is supplied.
    expect(link).toHaveAttribute('href', '#citation-defendant-title');
    expect(screen.queryByRole('link', { name: 'Something new' })).not.toBeInTheDocument();
    expect(screen.getByText('Something new')).toBeInTheDocument();
  });

  it('says plainly that an issued citation lacking an element prints as not valid', async () => {
    record = { ...pending, isIssued: true };
    check = {
      problems: [{ code: 'citation.issue.court-date', message: 'Set the court appearance date.' }],
      warnings: [],
    };
    mount();
    expect(await screen.findByText(/was issued without everything a citation must carry/)).toBeInTheDocument();
    expect(screen.getByText('Set the court appearance date.')).toBeInTheDocument();
  });

  it('says nothing about issuing a complete issued citation', async () => {
    record = { ...pending, isIssued: true };
    // A warning, so the test waits until the checklist has its answer before looking for what must not be there.
    check = { problems: [], warnings: [{ code: 'citation.issue.note', message: 'Checked.' }] };
    mount();
    await screen.findByText('Checked.');
    expect(screen.queryByText('Ready to issue.')).not.toBeInTheDocument();
    expect(screen.queryByText(/was issued without/)).not.toBeInTheDocument();
  });

  it('lists the corrections of an issued citation, newest first as the server gives them, with who and why', async () => {
    record = { ...pending, isIssued: true };
    check = { problems: [], warnings: [] };
    corrections = [
      {
        correctionId: 'k2',
        userId: 'me',
        userName: 'Officer Me',
        correctedAtUtc: '2026-11-22T15:00:00',
        reason: 'Court date was wrong on the copy',
      },
      { correctionId: 'k1', userId: 'u2', userName: null, correctedAtUtc: '2026-11-21T15:00:00', reason: null },
    ];
    const { container } = mount();
    const section = await screen.findByRole('region', { name: 'Corrections after issue' });
    const items = await within(section).findAllByRole('listitem');
    expect(items[0]).toHaveTextContent('Court date was wrong on the copy');
    expect(items[0]).toHaveTextContent('Nov 22, 2026, 09:00 CST by you');
    expect(items[1]).toHaveTextContent('No reason given');
    expect(items[1]).toHaveTextContent('by another user');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says an issued citation was not changed since, and shows no corrections on a pending one', async () => {
    record = { ...pending, isIssued: true };
    check = { problems: [], warnings: [] };
    corrections = [];
    const { unmount } = mount();
    expect(await screen.findByText('Not changed since it was issued.')).toBeInTheDocument();
    unmount();

    record = { ...pending };
    mount();
    await screen.findByRole('heading', { name: /Citation TX-0001/ });
    expect(screen.queryByRole('region', { name: 'Corrections after issue' })).not.toBeInTheDocument();
  });

  it('answers a 404 with "Citation not found"', async () => {
    readError = new ApiProblem(404, { status: 404, code: 'not-found', title: 'Not found' });
    mount();
    expect(await screen.findByRole('heading', { name: 'Citation not found' })).toBeInTheDocument();
  });
});
