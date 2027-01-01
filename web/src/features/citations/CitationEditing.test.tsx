// The citation record's editing, with the router, the session and the API replaced: Modify on a pending citation;
// "Correct issued citation…", never Modify or its key, on an issued one, and only after the warning, with the reason the
// agency requires; the save body carries the change and sends every other part back as the newest read has it.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { lockEvents } from '../../locks/lockEvents';
import type { Citation } from './api';
import { dateTimeParts, setDateTime } from '../../test/dateTime';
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
  hasStateCitationForm: true,
  citationMinimumWaivedOnEarlierHearingDemand: false,
  citationCorrectionReasonRequired: true,
};
const id = 'cccc0000-0000-4000-8000-000000000001';
let user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
let record: Citation;
const saved: unknown[] = [];
/** The agency's Court picklist setting: whether it requires a court. */
let courtRequired = false;
let saveAnswer: unknown;
let acquired = 0;
const incA = 'aaaa0000-0000-4000-8000-000000000001';
const incB = 'bbbb0000-0000-4000-8000-000000000002';
const linkedCharge = (chargeId: string, offenseName: string) => ({
  chargeId,
  offenseName,
  chargeLevel: 'Misdemeanor',
  levelLabel: 'Class C misdemeanor',
  statuteLabel: 'TC 545.351',
  isActive: true,
  isCitationEligible: true,
  linkedAtUtc: '2026-11-20T20:05:00',
  stateClass: null,
  ucrCode: '90Z',
});
const linkedIncident = (incidentId: string, incidentNum: string, incidentRecordNumber: number) => ({
  linkId: `link-${incidentId}`,
  citationId: id,
  incidentId,
  incidentNum,
  incidentRecordNumber,
  linkedAtUtc: '2026-11-20T20:05:00',
});
/** The citation's charges and incidents as the server answers them now. */
let chargesRead: ReturnType<typeof linkedCharge>[] = [];
let incidentsRead: ReturnType<typeof linkedIncident>[] = [];
/** Where the screen navigated to. */
const navigated: unknown[] = [];
/** The unsaved-changes guard as last rendered, and whether it would have asked at each navigation. */
let shouldBlock: (() => boolean) | undefined;
const blockedAtNavigate: boolean[] = [];
/** The writes about the citation and the lock's release, in order. */
const calls: string[] = [];
/** How many times the citation itself was read. */
let citationReads = 0;
/** What the issue check answers now. */
let checkProblems: { code: string; message: string }[] = [];
let issueAnswer: unknown;
let deleteAnswer: unknown;
/** When the delete was sent: whether this tab was still in edit mode, and whether the citation was marked deleted. */
let atDelete: { editing: boolean; marked: boolean } | undefined;
/** Reads of the citation's sub-resources (the issue check and its charges). */
let subReads = 0;
/** How many times the lock was renewed. */
let renewals = 0;
/** When set, the read of the citation's links fails. */
let linksReadFails = false;
/** The searched incident waits for supervisor review. */
let incidentUnderReview = false;
/** The in-effect requests (GET /charges/in-effect), as { on, ids }. */
const inEffectAsked: { on: string; ids: readonly string[] }[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: (options: { shouldBlockFn: () => boolean }) => {
    shouldBlock = options.shouldBlockFn;
    return { status: 'idle' };
  },
  useNavigate: () => (to: unknown) => {
    blockedAtNavigate.push(shouldBlock?.() ?? false);
    navigated.push(to);
    return Promise.resolve();
  },
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  // The server's rule, not the raw dates: no charge was in effect on Nov 21, 2026; every one was on any other date.
  chargesInEffectQuery: (on: string, ids: readonly string[]) => ({
    queryKey: ['charges', 'in-effect', on, [...ids]],
    queryFn: () => {
      inEffectAsked.push({ on, ids: [...ids] });
      return Promise.resolve(ids.map((cid) => ({ chargeId: cid, inEffect: on !== '2026-11-21' })));
    },
  }),
  chargeSearchQuery: (q: string, effectiveOn: string | undefined, citationEligibleOnly?: boolean) => ({
    queryKey: ['charges', 'search', q, effectiveOn ?? null, citationEligibleOnly ?? false],
    queryFn: () =>
      Promise.resolve([
        {
          id: 'c2',
          offenseName: 'Speeding',
          levelLabel: 'Class C misdemeanor',
          statuteCitation: 'TC 545.351',
          isActive: true,
          isCitationEligible: true,
        },
      ]),
  }),
}));
vi.mock('../arrests/api', async (original) => ({
  ...(await original<typeof import('../arrests/api')>()),
  // As the server answers with excludeVoidedAndArchived: no voided or archived ones.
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
              reviewStatus: incidentUnderReview ? 'Pending' : 'Approved',
              details: { incidentNum: '26-000222', description: 'Crash' },
            },
          ],
        },
      }),
    // As the real query: nothing is offered until the typing has settled. An option offered before then goes away when
    // the search runs, and takes with it the highlight that Enter chooses by.
    enabled: term.length > 0,
  }),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () =>
      Promise.resolve(
        type === 'Court'
          ? [
              { id: 'court1', label: 'Municipal Court' },
              { id: 'court2', label: 'Justice Court' },
            ]
          : type === 'Ethnicity'
            ? [
                { id: 'eth-h', label: 'Hispanic or Latino' },
                { id: 'eth-n', label: 'Not Hispanic or Latino' },
              ]
            : [],
      ),
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  nameSearchQuery: (term: string) => ({
    queryKey: ['names', 'search', term],
    queryFn: () =>
      Promise.resolve({
        items: term.startsWith('Reyes')
          ? [{ id: 'name1', recordNumber: 20001, lastOrBusinessName: 'Reyes', firstName: 'Ana' }]
          : [
              {
                id: 'name2',
                recordNumber: 20002,
                lastOrBusinessName: 'Diaz',
                firstName: 'Marco',
                socialSecurityNumber: '***-**-9999',
              },
            ],
      }),
  }),
  picklistSettingQuery: (type: string) => ({
    queryKey: ['setting', type, courtRequired],
    queryFn: () => Promise.resolve({ picklistType: type, isRequired: courtRequired }),
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  citationQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid],
    queryFn: () => {
      citationReads += 1;
      return Promise.resolve(record);
    },
  }),
  issueCitation: () => {
    calls.push('issue');
    if (issueAnswer instanceof Error) return Promise.reject(issueAnswer);
    record = { ...record, isIssued: true };
    return Promise.resolve(record);
  },
  deleteCitation: () => {
    calls.push('delete');
    atDelete = { editing: lockEvents.editing(), marked: client.getQueryData(['citations', 'deleted', id]) === true };
    if (deleteAnswer instanceof Error) return Promise.reject(deleteAnswer);
    return Promise.resolve();
  },
  issueCheckQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'issue-check'],
    queryFn: () => {
      subReads += 1;
      return Promise.resolve({ problems: checkProblems, warnings: [] });
    },
  }),
  citationNarrativesQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'narratives'],
    queryFn: () => {
      subReads += 1;
      return Promise.resolve([]);
    },
  }),
  citationCorrectionsQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'corrections'],
    queryFn: () => Promise.resolve([]),
  }),
  displayNamesQuery: () => ({ queryKey: ['users'], queryFn: () => Promise.resolve({}) }),
  citationChargesQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'charges'],
    queryFn: () => {
      subReads += 1;
      return linksReadFails ? Promise.reject(new Error('links read failed')) : Promise.resolve(chargesRead);
    },
  }),
  citationIncidentsQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'incidents'],
    queryFn: () => {
      subReads += 1;
      return linksReadFails ? Promise.reject(new Error('links read failed')) : Promise.resolve(incidentsRead);
    },
  }),
  violationFlagsQuery: () => ({
    queryKey: ['violation-flags'],
    queryFn: () =>
      Promise.resolve([
        { key: 'UnableToStop', label: 'Unable to stop', section: 'Offense', sectionTitle: 'Offense' },
        { key: 'Rain', label: 'Rain', section: 'Contributor', sectionTitle: 'Contributing conditions' },
        { key: 'Night', label: 'Night', section: 'Contributor', sectionTitle: 'Contributing conditions' },
      ]),
  }),
  picklistLabelsQuery: () => ({ queryKey: ['labels'], queryFn: () => Promise.resolve({ court1: 'Municipal Court' }) }),
  citationLockRoutes: () => ({
    acquire: () => {
      acquired += 1;
      record = { ...record, isLocked: true, lockedByUserId: 'me' };
      return Promise.resolve();
    },
    renew: () => {
      renewals += 1;
      return Promise.resolve();
    },
    release: () => {
      calls.push('release');
      record = { ...record, isLocked: false, lockedByUserId: null };
      return Promise.resolve();
    },
    releaseUrl: '/api/v1/citations/x/lock',
  }),
  saveCitation: async (_id: string, body: unknown) => {
    saved.push(body);
    if (saveAnswer instanceof Error) throw saveAnswer;
    record = { ...record, ...(body as object), version: 'v8' } as Citation;
    return record;
  },
}));

vi.mock('./citationNibrs', () => ({
  // The NIBRS section's own behaviour is ArresteeNibrsSection.test.tsx's: here it only has to be quiet.
  citationNibrsOwner: (cid: string) => ({
    kind: 'Citation',
    recordId: cid,
    report: {
      queryKey: ['citations', 'detail', cid, 'nibrs'],
      queryFn: async () => (await import('../nibrs/arrestee/testLists')).emptyReport(cid),
    },
    codeLists: {
      queryKey: ['citation-nibrs-code-lists'],
      queryFn: async () => (await import('../nibrs/arrestee/testLists')).arresteeLists,
    },
    save: () => Promise.resolve(),
    setLink: () => Promise.resolve(),
    mayWrite: true,
    enabled: () => true,
  }),
}));

const { CitationScreen } = await import('./CitationScreen');
const { courtDraftWarning } = await import('./citationForm');

let client: QueryClient;
let recent: ReturnType<typeof recentForm>;
function mount() {
  recent = recentForm();
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{recent.around(<CitationScreen id={id} />)}</QueryClientProvider>);
}

const base = {
  id,
  recordNumber: 40001,
  jurisdictionId: 'j',
  agencyId: 'a',
  version: 'v7',
  citationNum: 'CT-1',
  description: 'Speeding',
  issueDate: '2026-11-20T14:05:00',
  issuedAtZone: 'CST',
  issuedAtTimeUnknown: false,
  isIssued: false,
  isLocked: false,
  lockedByUserId: null,
  courtId: 'court1',
  locationId: null,
  defendantNameId: null,
  defendantName: '',
  defendantNameRecordNumber: null,
  createdBy: 'me',
  modifiedBy: null,
  createdAtUtc: '2026-11-20T20:05:00',
  updatedAtUtc: '2026-11-20T20:05:00',
  courtAppearanceZone: 'America/Chicago',
  atTimeOfName: null,
  officerProfile: { sourceNameId: null, sourceNameRecordNumber: null, officerName: 'Ofc. Chen' },
  vehicle: { plateNumber: 'ABC1234', isCommercial: false, carriesHazardousMaterial: false },
  offenseDetails: {
    courtAppearanceDateTime: '2026-12-15T09:00:00',
    defendantDemandedEarlierHearing: false,
    affidavitSignedDate: '2026-11-20T00:00:00',
  },
  texasDetails: { docketNumber: 'D-1', pageNumber: null },
  violationFlags: [],
  needsCorrection: false,
} as unknown as Citation;

const withDefendant = {
  ...base,
  defendantNameId: 'name1',
  defendantName: 'Reyes, Ana',
  defendantNameRecordNumber: 20001,
  atTimeOfName: {
    sourceNameId: 'name1',
    sourceNameRecordNumber: 20001,
    nameType: 'Person',
    lastOrBusinessName: 'Reyes',
    firstName: 'Ana',
    socialSecurityNumber: '***-**-1234',
    isCitizen: false,
    primaryAddress: { locationId: null, locationRecordNumber: null, address: '1 Main St' },
    lastCopiedAtUtc: '2026-11-20T20:05:00',
    lastCopiedByUserId: 'me',
  },
} as unknown as Citation;

const save = () => userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);

describe('the defendant and the snapshot', () => {
  beforeEach(() => {
    user = {
      userId: 'me',
      permissions: ['citation.read', 'citation.write', 'picklist.read', 'name.read', 'name.write', 'location.read'],
    };
    record = withDefendant;
    saved.length = 0;
    saveAnswer = undefined;
    acquired = 0;
  });

  async function modify() {
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
  }

  it('edits the snapshot as the citation’s own record and keeps the stored SSN by sending its mask back', async () => {
    const { container } = mount();
    // Read: the snapshot, apart from the name record, which is a link to the person as they are now.
    const card = await screen.findByRole('region', { name: 'Defendant at the time of the citation' });
    expect(within(card).getByText(/Kept on this citation, apart from the name record/)).toBeInTheDocument();
    await modify();
    const section = screen.getByRole('region', { name: 'Defendant at the time of the citation' });
    expect(within(section).getByText(/the person as they are now/)).toBeInTheDocument();
    // The SSN is only ever the mask, read only until the user replaces it.
    const ssn = within(section).getByRole('textbox', { name: 'SSN' });
    expect(ssn).toHaveValue('***-**-1234');
    expect(ssn).toHaveAttribute('readonly');
    const first = within(section).getByRole('textbox', { name: 'First name' });
    await userEvent.clear(first);
    await userEvent.type(first, 'Anna');
    expect((await axe(container)).violations).toEqual([]);
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      defendantNameId: 'name1',
      refreshAtTimeOfName: false,
      atTimeOfName: {
        lastOrBusinessName: 'Reyes',
        firstName: 'Anna',
        socialSecurityNumber: '***-**-1234',
        primaryAddress: { address: '1 Main St' },
      },
    });
  });

  it('records the defendant’s ethnicity beside the race, from the agency’s Ethnicity list', async () => {
    mount();
    await modify();
    const section = screen.getByRole('region', { name: 'Defendant at the time of the citation' });
    expect(within(section).getByRole('button', { name: /Race/ })).toBeInTheDocument();
    await userEvent.click(within(section).getByRole('button', { name: /Ethnicity/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Hispanic or Latino' }));
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ atTimeOfName: { ethnicityId: 'eth-h' } });
  });

  it('asks the on-screen keyboard for digits on the height, weight, year and speed fields', async () => {
    mount();
    await screen.findByRole('region', { name: 'Defendant at the time of the citation' });
    await modify();
    for (const name of ['Height', 'Weight (lbs)', 'Plate year', 'Model year', 'Speed (mph)']) {
      expect(screen.getByRole('textbox', { name })).toHaveAttribute('inputmode', 'numeric');
    }
  });

  it('replaces the SSN only when the user says so, and can go back to the stored one', async () => {
    mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Replace SSN' }));
    const ssn = screen.getByRole('textbox', { name: 'SSN' });
    expect(ssn).toHaveValue('');
    await userEvent.type(ssn, '123-45-6789');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ atTimeOfName: { socialSecurityNumber: '123-45-6789' } });
  });

  it('goes back to the stored SSN on "Keep current SSN", sending its mask, never the number typed', async () => {
    mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Replace SSN' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'SSN' }), '123-45-6789');
    await userEvent.click(screen.getByRole('button', { name: 'Keep current SSN' }));
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-1234');
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveFocus();
    await userEvent.type(screen.getByRole('textbox', { name: 'Middle name' }), 'L');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ atTimeOfName: { middleName: 'L', socialSecurityNumber: '***-**-1234' } });
    expect(JSON.stringify(saved[0])).not.toContain('123-45-6789');
  });

  it('follows a newer read’s defendant until the snapshot is typed in, so the edit goes to the person shown', async () => {
    mount();
    await screen.findByRole('button', { name: /^Modify/ });
    // Another user linked another name before this user began: Modify reads the citation again.
    record = {
      ...withDefendant,
      version: 'v8',
      defendantNameId: 'name9',
      atTimeOfName: { ...withDefendant.atTimeOfName, firstName: 'Bea', lastOrBusinessName: 'Ortiz' },
    } as Citation;
    await modify();
    const first = await screen.findByDisplayValue('Bea');
    await userEvent.type(first, 'trice');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name9', atTimeOfName: { firstName: 'Beatrice' } });
    expect(screen.queryByText('The defendant changed while you were editing')).toBeNull();
  });

  it('asks before Release drops NIBRS fields typed but not saved', async () => {
    mount();
    await modify();
    await userEvent.click(await screen.findByRole('button', { name: 'Edit NIBRS fields' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Age (DE 47)' }), '30');
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Release without saving?' });
    expect(
      within(dialog).getByText('The NIBRS fields typed on this citation have not been saved.'),
    ).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard changes' }));
    await screen.findByRole('button', { name: /^Modify/ });
    expect(screen.queryByRole('textbox', { name: 'Age (DE 47)' })).toBeNull();
  });

  it('keeps the edit open after Save while NIBRS fields typed there are not saved yet', async () => {
    mount();
    await modify();
    await userEvent.click(await screen.findByRole('button', { name: 'Edit NIBRS fields' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Age (DE 47)' }), '30');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' more');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Age (DE 47)' })).toHaveValue('30');
  });

  it.each([
    ['Location', recentRecord('Location', 'loc-9', '100 Main St')],
    ['Appearance location', recentRecord('Location', 'loc-9', '100 Main St')],
    ['Officer', recentRecord('Name', 'name2', 'Diaz, Marco', { recordNumber: 20002 })],
  ])('offers nothing to undo in %s once it is saved, though that keeps the edit open', async (field, given) => {
    mount();
    await modify();
    await userEvent.click(await screen.findByRole('button', { name: 'Edit NIBRS fields' }));
    // The form's own focus for a new edit comes first: what is typed here keeps the edit open.
    await focusHasCome();
    await userEvent.type(screen.getByRole('textbox', { name: 'Age (DE 47)' }), '30');
    expect(screen.getByRole('textbox', { name: 'Age (DE 47)' })).toHaveValue('30');
    recent.use(given, field);
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    expect(recent.undo()).toBe(false);
  });

  it('drops a staged defendant when the changes are discarded on Release', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await screen.findByText(/copied from Diaz, Marco’s name record/);
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Release without saving?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard changes' }));
    await modify();
    expect(screen.queryByText(/copied from Diaz/)).toBeNull();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name1' });
  });

  it('refuses a date of birth left half typed rather than clear it', async () => {
    record = {
      ...withDefendant,
      atTimeOfName: { ...withDefendant.atTimeOfName, dateOfBirth: '1990-04-02T00:00:00' },
    } as Citation;
    mount();
    await modify();
    const dob = screen.getByLabelText('Date of birth');
    fireEvent.change(dob, { target: { value: '' } });
    Object.defineProperty(dob, 'validity', { value: { badInput: true }, configurable: true });
    await save();
    await waitFor(() => expect(dob).toHaveAccessibleDescription(/Enter the whole date, or clear the field\./));
    expect(saved).toHaveLength(0);
  });

  it('sends no snapshot when nothing in it is changed', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name1', atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('changes the defendant: the server copies their details, and none of the previous person’s are shown', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    const option = await screen.findByRole('option', { name: /Diaz, Marco/ });
    // A name's identifiers are never shown in the results.
    expect(option).not.toHaveTextContent('9999');
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(await screen.findByText(/copied from Diaz, Marco’s name record when you save/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'SSN' })).toBeNull();
    expect(screen.queryByRole('textbox', { name: 'First name' })).toBeNull();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    // No snapshot, so no SSN mask, goes with the new defendant.
    expect(saved[0]).toMatchObject({ defendantNameId: 'name2', atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('asks before discarding snapshot edits for another defendant, and keeps them on Cancel', async () => {
    mount();
    await modify();
    const first = screen.getByRole('textbox', { name: 'First name' });
    await userEvent.type(first, 'x');
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    const dialog = await screen.findByRole('alertdialog', { name: /Discard your changes to the defendant/ });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Anax');
    expect(screen.queryByText(/copied from Diaz/)).toBeNull();
  });

  it("discards the snapshot edits on the user's word, and sends no snapshot or mask with the new defendant", async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'First name' }), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Replace SSN' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'SSN' }), '123-45-6789');
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    const dialog = await screen.findByRole('alertdialog', { name: /Discard your changes to the defendant/ });
    expect((await axe(dialog)).violations).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard them' }));
    expect(await screen.findByText(/copied from Diaz, Marco’s name record/)).toBeInTheDocument();
    // Staged from the dialog: said to a screen reader as a choice in the search is.
    expect(screen.getByText('Diaz, Marco will be the defendant on save.')).toBeInTheDocument();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name2', atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('discards the typed snapshot for good: Undo of the staged defendant shows the details as recorded', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'First name' }), 'x');
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    const dialog = await screen.findByRole('alertdialog', { name: /Discard your changes to the defendant/ });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard them' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Undo the change of defendant' }));
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Ana');
    // Nothing is left to save: Release lets go without asking.
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    expect(screen.queryByRole('alertdialog', { name: 'Release without saving?' })).toBeNull();
  });

  it('ends a saved change of defendant: Modify again starts from the new one with nothing staged', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await save();
    await screen.findByText('Saved.');
    // As the server does: Diaz's details copied into the snapshot.
    record = {
      ...record,
      atTimeOfName: { ...withDefendant.atTimeOfName, lastOrBusinessName: 'Diaz', firstName: 'Marco' },
    } as Citation;
    await modify();
    expect(screen.queryByText(/copied from Diaz/)).toBeNull();
    await userEvent.type(await screen.findByDisplayValue('Marco'), 'x');
    await save();
    await waitFor(() => expect(saved).toHaveLength(2));
    // The edit is for the defendant just saved, not refused as if someone else had changed it.
    expect(saved[1]).toMatchObject({ defendantNameId: 'name2', atTimeOfName: { firstName: 'Marcox' } });
  });

  it('stages a person from the Recent panel, as the search does, with the field’s own Undo (roadmap 5.1)', async () => {
    mount();
    await screen.findByRole('button', { name: /^Modify/ });
    expect(recent.offers('person')).toEqual([]);
    await modify();
    expect(recent.offers('person')).toEqual(['Defendant', 'Officer']);
    recent.use(recentRecord('Name', 'name1', 'Reyes, Ana'), 'Defendant');
    await waitFor(() => expect(screen.getAllByText('Reyes, Ana is already the defendant.')).toHaveLength(2));
    recent.use(recentRecord('Name', 'name2', 'Diaz, Marco'), 'Defendant');
    expect(await screen.findByText(/copied from Diaz, Marco’s name record/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Undo the change of defendant' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name2', atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('puts back what was staged for the defendant with a phone’s Undo, a removal too', async () => {
    mount();
    await modify();
    const diaz = recentRecord('Name', 'name2', 'Diaz, Marco');
    await userEvent.click(screen.getByRole('button', { name: 'Remove the defendant' }));
    recent.use(diaz, 'Defendant');
    expect(screen.queryByText(/Removed from the citation on save/)).toBeNull();
    recent.undo();
    expect(screen.getByText(/Removed from the citation on save/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Keep the defendant' }));

    await userEvent.click(screen.getByRole('button', { name: 'Copy from the name record' }));
    recent.use(diaz, 'Defendant');
    recent.undo();
    expect(screen.queryByText('Diaz, Marco')).toBeNull();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name1', refreshAtTimeOfName: true });
  });

  it('lets go of what was typed in the search when a person comes from the Recent panel, as a choice there does', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Di');
    recent.use(recentRecord('Name', 'name2', 'Diaz, Marco'), 'Defendant');
    expect(screen.getByRole('combobox', { name: 'Change the defendant' })).toHaveValue('');
  });

  it('says that a person is the defendant already only until another is staged', async () => {
    mount();
    await modify();
    recent.use(recentRecord('Name', 'name1', 'Reyes, Ana'), 'Defendant');
    expect(recent.line()).toBe('Reyes, Ana is already the defendant.');
    await focusHasCome();
    expect(screen.getByRole('group', { name: 'Defendant' })).toHaveFocus();
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    expect(recent.line()).toBe('Reyes, Ana is already the defendant.');
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await waitFor(() => expect(recent.line()).toBeUndefined());
  });

  it('asks before a person from the Recent panel discards the snapshot edits', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'First name' }), 'x');
    recent.use(recentRecord('Name', 'name2', 'Diaz, Marco'), 'Defendant');
    const dialog = await screen.findByRole('alertdialog', { name: /Discard your changes to the defendant/ });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Anax');
  });

  it('undoes a staged defendant, and the save keeps the one recorded', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await userEvent.click(await screen.findByRole('button', { name: 'Undo the change of defendant' }));
    expect(screen.getByRole('combobox', { name: 'Change the defendant' })).toHaveFocus();
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Ana');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name1', atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('keeps focus on the section when a copy is staged and undone', async () => {
    mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Copy from the name record' }));
    const keep = await screen.findByRole('button', { name: 'Keep the details recorded' });
    await waitFor(() => expect(keep).toHaveFocus());
    await userEvent.click(keep);
    await waitFor(() =>
      expect(screen.getByRole('heading', { name: 'Defendant at the time of the citation' })).toHaveFocus(),
    );
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Ana');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ refreshAtTimeOfName: false, atTimeOfName: null });
  });

  it('keeps person-only values of a business on screen, with a note, and names the business', async () => {
    record = {
      ...withDefendant,
      atTimeOfName: {
        ...withDefendant.atTimeOfName,
        nameType: 'Business',
        lastOrBusinessName: 'Acme Haulage',
        // The first name is the only person value: clearing it is the last one.
        socialSecurityNumber: null,
      },
    } as Citation;
    mount();
    await modify();
    expect(screen.getByRole('textbox', { name: /Business name/ })).toHaveValue('Acme Haulage');
    // "Ana" is a person's value on a business: kept visible so it can be cleared, never hidden while it is sent.
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Ana');
    expect(screen.getByText(/apply to a person/)).toBeInTheDocument();
    // Clearing the last of them keeps the field being typed in, and focus with it.
    const first = screen.getByRole('textbox', { name: 'First name' });
    await userEvent.clear(first);
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveFocus();
  });

  it('copies the details afresh from the name record on save, with no snapshot sent', async () => {
    mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Copy from the name record' }));
    expect(await screen.findByText(/copied again from the name record when you save/)).toBeInTheDocument();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name1', atTimeOfName: null, refreshAtTimeOfName: true });
  });

  it('removes the defendant on save: no name record, no snapshot sent, the details recorded kept', async () => {
    const { container } = mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Remove the defendant' }));
    // The button that undoes it takes the focus, and the details stay on screen, read only, until the save.
    expect(await screen.findByRole('button', { name: 'Keep the defendant' })).toHaveFocus();
    expect(screen.getByText('The defendant will be removed on save. The details recorded stay.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveAttribute('readonly');
    expect((await axe(container)).violations).toEqual([]);
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: null, atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('keeps the defendant when a staged removal is undone, and the save sends the one recorded', async () => {
    mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Remove the defendant' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Keep the defendant' }));
    expect(screen.getByRole('textbox', { name: 'First name' })).not.toHaveAttribute('readonly');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' more');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name1' });
  });

  it('asks before discarding snapshot edits for a removal, and sends none of them', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'First name' }), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Remove the defendant' }));
    const dialog = await screen.findByRole('alertdialog', { name: /Discard your changes to the defendant/ });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard them' }));
    expect(await screen.findByRole('textbox', { name: 'First name' })).toHaveValue('Ana');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: null, atTimeOfName: null });
  });

  it('does not promise a copy from the name record once a removal is staged on a citation with no details', async () => {
    record = { ...withDefendant, atTimeOfName: null } as unknown as Citation;
    mount();
    await modify();
    expect(screen.getByText(/copies them from the name record/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Remove the defendant' }));
    await screen.findByRole('button', { name: 'Keep the defendant' });
    expect(screen.queryByText(/copies them from the name record/)).toBeNull();
    expect(screen.getByText('No details were recorded for the defendant.')).toBeInTheDocument();
  });

  it('drops a staged removal when the defendant as recorded is chosen again', async () => {
    mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Remove the defendant' }));
    await userEvent.type(screen.getByRole('combobox', { name: 'Change the defendant' }), 'Reyes');
    await screen.findByRole('option', { name: /Reyes, Ana/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Keep the defendant' })).toBeNull());
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' kept');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ defendantNameId: 'name1' });
  });

  it('removes a defendant who was changed meanwhile only after showing the change', async () => {
    mount();
    await modify();
    await userEvent.click(screen.getByRole('button', { name: 'Remove the defendant' }));
    record = { ...record, defendantNameId: 'name9', version: 'v8' } as Citation;
    await save();
    expect(await screen.findByText('The defendant changed while you were editing')).toBeInTheDocument();
    expect(saved).toHaveLength(0);
  });

  it('offers the removal to a role that cannot read names, as the classic page did', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    mount();
    await modify();
    expect(screen.getByRole('button', { name: 'Remove the defendant' })).toBeInTheDocument();
  });

  it('keeps the snapshot typed for one defendant off another read while editing, and sends nothing', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'First name' }), 'x');
    // Another user links another name; this screen reads it while the edit is open (as on focus).
    record = {
      ...record,
      defendantNameId: 'name9',
      version: 'v8',
      atTimeOfName: { ...withDefendant.atTimeOfName, lastOrBusinessName: 'Ortiz' },
    } as Citation;
    await act(() => client.invalidateQueries({ queryKey: ['citations'] }));
    // The untouched fields follow the newer read; the typed one stays.
    await screen.findByDisplayValue('Ortiz');
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Anax');
    await save();
    expect(await screen.findByText('The defendant changed while you were editing')).toBeInTheDocument();
    expect(saved).toHaveLength(0);
  });

  it('sends nothing when another user changed the defendant after the snapshot was edited', async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'First name' }), 'x');
    record = { ...record, defendantNameId: 'name9', version: 'v8' } as Citation;
    await save();
    expect(await screen.findByText('The defendant changed while you were editing')).toBeInTheDocument();
    expect(saved).toHaveLength(0);
  });

  it('offers no name search, new name or copy to a role that cannot read names, but still the snapshot', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    mount();
    await modify();
    expect(screen.queryByRole('combobox', { name: /defendant/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /New name/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Copy from the name record' })).toBeNull();
    expect(screen.queryByText(/the person as they are now/)).toBeNull();
    expect(screen.getByRole('textbox', { name: 'First name' })).not.toHaveAttribute('readonly');
  });

  it('offers "New name…" only with name.write', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read', 'name.read'] };
    mount();
    await modify();
    expect(screen.getByRole('combobox', { name: 'Change the defendant' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /New name/ })).toBeNull();
  });
});

describe('editing a citation', () => {
  beforeEach(() => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    record = base;
    saved.length = 0;
    saveAnswer = undefined;
    acquired = 0;
    courtRequired = false;
    settings.citationCorrectionReasonRequired = true;
  });

  /** Opens the correction of an issued citation, past the warning. */
  async function startCorrection() {
    await userEvent.click(await screen.findByRole('button', { name: /Correct issued citation…/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' })).getByRole('button', {
        name: 'Continue',
      }),
    );
    await screen.findByText(/You are editing/);
  }

  it('modifies a pending citation at once and saves the change with every other part as read', async () => {
    const { container } = mount();
    client.setQueryData(['restrictions', 'citations', id, 'marks'], { categories: [], canRestrict: false });
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    expect(acquired).toBe(1);
    const description = screen.getByRole('textbox', { name: 'Description' });
    await userEvent.clear(description);
    await userEvent.type(description, 'Speeding in a school zone');
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      description: 'Speeding in a school zone',
      citationNum: 'CT-1',
      courtId: 'court1',
      issueDate: '2026-11-20T14:05:00',
      issueTimeUnknown: null,
      expectedVersion: 'v7',
      atTimeOfName: null,
      violationFlags: null,
      officerProfile: { officerName: 'Ofc. Chen' },
      vehicle: { plateNumber: 'ABC1234' },
      offenseDetails: { courtAppearanceDateTime: '2026-12-15T09:00:00', affidavitSignedDate: '2026-11-20' },
      texasDetails: { docketNumber: 'D-1', pageNumber: null },
    });
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    // Save ends the edit and releases the lock, as on the incident: Modify is offered again, not "Resume editing".
    expect(await screen.findByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    expect(record.isLocked).toBe(false);
    expect(screen.queryByText(/You are editing/)).not.toBeInTheDocument();
    // Whom it cites decides whether it is marked Juvenile, which the line at its top says.
    expect(client.getQueryState(['restrictions', 'citations', id, 'marks'])?.isInvalidated).toBe(true);
  });

  it('offers "Correct issued citation…" on an issued one, never Modify, and takes the lock only after the warning', async () => {
    record = { ...base, isIssued: true };
    mount();
    const correct = await screen.findByRole('button', { name: /Correct issued citation…/ });
    expect(screen.queryByRole('button', { name: /^Modify/ })).not.toBeInTheDocument();
    // The Modify key does nothing on an issued citation.
    fireEvent.keyDown(document.body, { key: 'F2' });
    expect(acquired).toBe(0);

    await userEvent.click(correct);
    const dialog = await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' });
    expect(within(dialog).getByText(/a change here does not change it/)).toBeInTheDocument();
    expect((await axe(dialog)).violations).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(acquired).toBe(0);

    await userEvent.click(screen.getByRole('button', { name: /Correct issued citation…/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' })).getByRole('button', {
        name: 'Continue',
      }),
    );
    await screen.findByText(/You are editing/);
    expect(acquired).toBe(1);
    expect(screen.getByText('Correcting an issued citation')).toBeInTheDocument();
  });

  it('releases the lock when a correction of an issued citation is saved, offering the correction again', async () => {
    record = { ...base, isIssued: true };
    mount();
    await startCorrection();
    const description = screen.getByRole('textbox', { name: 'Description' });
    await userEvent.clear(description);
    await userEvent.type(description, 'Corrected');
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for the correction/ }), 'Typo on the copy');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: /Correct issued citation…/ })).toBeInTheDocument();
    expect(record.isLocked).toBe(false);
  });

  it('asks why on a correction where the agency requires it, refuses none before sending, and sends the reason', async () => {
    record = { ...base, isIssued: true };
    const { container } = mount();
    await startCorrection();
    const reason = screen.getByRole('textbox', { name: /Reason for the correction/ });
    expect(reason).toBeRequired();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' 45 in a 30');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() =>
      expect(reason).toHaveAccessibleDescription(/Say why you are correcting this issued citation\./),
    );
    expect(saved).toHaveLength(0);
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.type(reason, '  Speed was misread  ');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ description: 'Speeding 45 in a 30', correctionReason: 'Speed was misread' });

    // The next correction gives its own reason: the field starts empty again.
    await screen.findByText('Saved.');
    await startCorrection();
    expect(screen.getByRole('textbox', { name: /Reason for the correction/ })).toHaveValue('');
  });

  it("puts the server's refusal of the reason on its field and keeps the edit", async () => {
    record = { ...base, isIssued: true };
    // The screen read the agency as not requiring one; the server, which decides, does.
    settings.citationCorrectionReasonRequired = false;
    mount();
    await startCorrection();
    const reason = screen.getByRole('textbox', { name: /Reason for the correction/ });
    expect(reason).not.toBeRequired();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    saveAnswer = new ApiProblem(400, {
      status: 400,
      code: 'validation',
      title: 'Validation failed',
      errors: { CorrectionReason: ['Say why you are correcting this issued citation.'] },
    });
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() =>
      expect(reason).toHaveAccessibleDescription(/Say why you are correcting this issued citation\./),
    );
    expect(saved[0]).toMatchObject({ correctionReason: null });
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Speeding again');
  });

  it('saves a correction without a reason where the agency lets it', async () => {
    record = { ...base, isIssued: true };
    settings.citationCorrectionReasonRequired = false;
    mount();
    await startCorrection();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ description: 'Speeding again', correctionReason: null });
  });

  it('saves a pending citation without the court the agency requires, warning; an issued one needs it', async () => {
    courtRequired = true;
    record = { ...base, courtId: null };
    // Not on fields kept on screen read only (a save refused for a newer version), where nothing can be saved.
    const conflicted = mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    expect(await screen.findByText(courtDraftWarning)).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    saveAnswer = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' });
    await save();
    expect(await screen.findByText('This citation changed since you began editing')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Speeding again');
    expect(screen.queryByText(courtDraftWarning)).toBeNull();
    conflicted.unmount();

    saved.length = 0;
    saveAnswer = undefined;
    const view = mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    expect(await screen.findByText(courtDraftWarning)).toBeInTheDocument();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ courtId: null });
    view.unmount();

    // Issued: the save is refused without a court, as the server refuses it, and the field no longer warns.
    saved.length = 0;
    settings.citationCorrectionReasonRequired = false;
    record = { ...base, courtId: null, isIssued: true };
    mount();
    await startCorrection();
    await save();
    expect((await screen.findAllByText('Court is required.')).length).toBeGreaterThan(0);
    expect(saved).toHaveLength(0);
    expect(screen.queryByText(courtDraftWarning)).toBeNull();
  });

  it('asks no reason when a pending citation is modified', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    expect(screen.queryByRole('textbox', { name: /Reason for the correction/ })).not.toBeInTheDocument();
  });

  it('refuses to clear an issued citation’s number before sending anything', async () => {
    record = { ...base, isIssued: true, isLocked: true, lockedByUserId: 'me' };
    settings.citationCorrectionReasonRequired = false;
    mount();
    // Held by this user already (another tab): resuming an issued citation's edit asks first too.
    await userEvent.click(await screen.findByRole('button', { name: /Resume editing/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' })).getByRole('button', {
        name: 'Continue',
      }),
    );
    await screen.findByText(/You are editing/);
    await userEvent.clear(screen.getByRole('textbox', { name: 'Citation number' }));
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    expect((await screen.findAllByText('An issued citation keeps its citation number.')).length).toBeGreaterThan(0);
    expect(saved).toHaveLength(0);
  });

  it('asks before clearing a pending citation’s saved number, which is not assigned again', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.clear(screen.getByRole('textbox', { name: 'Citation number' }));
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    const dialog = await screen.findByRole('alertdialog', { name: 'Clear the citation number?' });
    expect(saved).toHaveLength(0);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Clear it and save' }));
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ citationNum: null });
  });

  it('ends the edit on a version conflict and keeps the values read only', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    saveAnswer = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' });
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    expect(await screen.findByText('This citation changed since you began editing')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Show the newest version' })).toBeInTheDocument();
  });

  it('takes the lock with the Modify key on a pending citation (the control for the issued case)', async () => {
    mount();
    await screen.findByRole('button', { name: /^Modify/ });
    fireEvent.keyDown(document.body, { key: 'F2' });
    await screen.findByText(/You are editing/);
    expect(acquired).toBe(1);
  });

  it('asks before releasing with unsaved changes, and keeps editing on Cancel', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Release without saving?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Speeding again');
    expect(saved).toHaveLength(0);
  });

  it('offers no Modify or correction without citation.write', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'picklist.read'] };
    mount();
    expect(await screen.findByText('You can read this citation but not edit it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Modify|Correct issued/ })).not.toBeInTheDocument();
  });
});

describe('the rest of the form: vehicle, violation, court appearance, officer and the state’s fields', () => {
  beforeEach(() => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    record = base;
    saved.length = 0;
    saveAnswer = undefined;
    acquired = 0;
    settings.citationCorrectionReasonRequired = true;
    settings.hasStateCitationForm = true;
    settings.citationMinimumWaivedOnEarlierHearingDemand = false;
  });
  afterAll(() => {
    settings.hasStateCitationForm = true;
    settings.citationMinimumWaivedOnEarlierHearingDemand = false;
  });

  async function modify() {
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
  }

  it('edits the vehicle, violation and flags under the lock and sends every other part as read', async () => {
    record = {
      ...base,
      violationFlags: [{ key: 'Rain', source: 'Charge', sourceChargeLinkId: 'link1' }],
    } as Citation;
    const { container } = mount();
    // Read: the flags by their labels, the charge's said to be the charge's.
    await waitFor(() =>
      expect(
        within(screen.getByRole('region', { name: 'Violation' })).getByText('Rain (from a charge)'),
      ).toBeInTheDocument(),
    );
    await modify();
    const plate = screen.getByRole('textbox', { name: 'Plate number' });
    await userEvent.clear(plate);
    await userEvent.type(plate, 'XYZ9876');
    await userEvent.type(screen.getByRole('textbox', { name: 'Speed (mph)' }), '62');
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Night' }));
    // A charge's flag is ticked and cannot be changed here.
    const fromCharge = screen.getByRole('checkbox', { name: 'Rain (from a charge)' });
    expect(fromCharge).toBeChecked();
    expect(fromCharge).toHaveAttribute('aria-readonly', 'true');
    expect((await axe(container)).violations).toEqual([]);
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      vehicle: { plateNumber: 'XYZ9876', isCommercial: false },
      offenseDetails: {
        speedMph: 62,
        courtAppearanceDateTime: '2026-12-15T09:00:00',
        affidavitSignedDate: '2026-11-20',
      },
      violationFlags: ['Night'],
      officerProfile: { officerName: 'Ofc. Chen' },
      texasDetails: { docketNumber: 'D-1', pageNumber: null },
      description: 'Speeding',
    });
  });

  it('shows a plate state or year saved without a plate number', async () => {
    record = {
      ...base,
      vehicle: { plateNumber: null, plateYear: 2026, isCommercial: false, carriesHazardousMaterial: false },
    } as Citation;
    mount();
    expect(await screen.findByRole('region', { name: 'Vehicle' })).toHaveTextContent(/Plate\s*2026/);
  });

  it('unticks a flag ticked by hand, sending the list without it', async () => {
    record = {
      ...base,
      violationFlags: [
        { key: 'UnableToStop', source: 'Manual', sourceChargeLinkId: null },
        { key: 'Night', source: 'Manual', sourceChargeLinkId: null },
      ],
    } as Citation;
    mount();
    await modify();
    const box = await screen.findByRole('checkbox', { name: 'Unable to stop' });
    expect(box).toBeChecked();
    await userEvent.click(box);
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ violationFlags: ['Night'] });
  });

  it('refuses a court appearance left half typed rather than clear it', async () => {
    mount();
    await modify();
    // A date with its time cleared is kept as typed, never read as a cleared appearance.
    setDateTime('Court appearance date and time', '2027-01-05T');
    const { date } = dateTimeParts('Court appearance date and time');
    await save();
    await waitFor(() => expect(date).toHaveAccessibleDescription(/Enter a date and time\./));
    expect(saved).toHaveLength(0);
  });

  it('refuses a court appearance whose date is still half typed when the form is saved from it', async () => {
    mount();
    await modify();
    const { date } = dateTimeParts('Court appearance date and time');
    // Still in the date part: the browser has fired no change and the field has not been left.
    Object.defineProperty(date, 'validity', { value: { badInput: true }, configurable: true });
    await save();
    await waitFor(() =>
      expect(date).toHaveAccessibleDescription(/Enter the whole date and time, or clear the field\./),
    );
    expect(saved).toHaveLength(0);
  });

  it('refuses a court appearance whose date is left half typed', async () => {
    mount();
    await modify();
    const { date } = dateTimeParts('Court appearance date and time');
    // A browser reports a half-typed date as blank, with badInput set, and fires no change: leaving the date keeps it.
    Object.defineProperty(date, 'validity', { value: { badInput: true }, configurable: true });
    fireEvent.change(date, { target: { value: '' } });
    fireEvent.blur(date);
    await save();
    await waitFor(() => expect(date).toHaveAccessibleDescription(/Enter a date and time\./));
    expect(saved).toHaveLength(0);
  });

  it("puts the server's refusal on the part's field and keeps the edit", async () => {
    mount();
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'Zone (mph)' }), '35');
    saveAnswer = new ApiProblem(400, {
      status: 400,
      code: 'validation',
      title: 'Validation failed',
      errors: { 'OffenseDetails.ZoneMph': ["'Zone Mph' must be greater than or equal to '0'."] },
    });
    await save();
    const zone = screen.getByRole('textbox', { name: 'Zone (mph)' });
    await waitFor(() => expect(zone).toHaveAccessibleDescription(/greater than or equal/));
    expect(zone).toHaveValue('35');
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
  });

  it('refuses an officer with no name before sending anything', async () => {
    mount();
    await modify();
    await userEvent.clear(screen.getByRole('textbox', { name: 'Officer name' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Badge or ID' }), '412');
    await save();
    expect(await screen.findByRole('alert', { name: /needs attention/ })).toHaveTextContent(
      /Officer name: Enter the officer/,
    );
    expect(saved).toHaveLength(0);
  });

  it('takes the officer from a name record, sending its id and record number, and keeps the name typed', async () => {
    user = { ...user, permissions: [...user.permissions, 'name.read'] };
    mount();
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Take the officer from a name record' }), 'Diaz');
    await screen.findByRole('option', { name: /Diaz, Marco/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(await screen.findByText('Name record #20002')).toBeInTheDocument();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      officerProfile: { sourceNameId: 'name2', sourceNameRecordNumber: 20002, officerName: 'Ofc. Chen' },
    });
  });

  it('takes the officer from the Recent panel: the name is filled only where none is typed, and Undo takes both back', async () => {
    user = { ...user, permissions: [...user.permissions, 'name.read'] };
    mount();
    await modify();
    const name = screen.getByRole('textbox', { name: 'Officer name' });
    const diaz = recentRecord('Name', 'name2', 'Diaz, Marco', { recordNumber: 20002, fullName: 'Diaz, Marco Luis' });
    recent.use(diaz, 'Officer');
    expect(await screen.findByText('Name record #20002')).toBeInTheDocument();
    expect(name).toHaveValue('Ofc. Chen');
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(screen.queryByText('Name record #20002')).toBeNull();
    await focusHasCome();
    await userEvent.clear(name);
    recent.use(diaz, 'Officer');
    // With the middle name, as the search fills it: it is saved.
    expect(name).toHaveValue('Diaz, Marco Luis');
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(name).toHaveValue('');
    // A name typed after the drop is the user's own: Undo leaves it.
    recent.use(diaz, 'Officer');
    await focusHasCome();
    expect(screen.getByRole('group', { name: 'Officer' })).toHaveFocus();
    await userEvent.clear(name);
    await userEvent.type(name, 'Sgt. Alvarez');
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(name).toHaveValue('Sgt. Alvarez');
    expect(screen.queryByText('Name record #20002')).toBeNull();
    await focusHasCome();
    await userEvent.clear(name);
    await userEvent.type(screen.getByRole('combobox', { name: /^Take the officer from/ }), 'Di');
    recent.use(diaz, 'Officer');
    // What was typed in the search goes, as after a choice there.
    expect(screen.getByRole('combobox', { name: /^Take the officer from/ })).toHaveValue('');
    // The same person again changes nothing: Undo still takes back what the first brought.
    recent.use(diaz, 'Officer');
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(name).toHaveValue('');
    expect(screen.queryByText('Name record #20002')).toBeNull();
    recent.use(diaz, 'Officer');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      officerProfile: { sourceNameId: 'name2', sourceNameRecordNumber: 20002, officerName: 'Diaz, Marco Luis' },
    });
  });

  it('offers no name record search, and shows no name record, without name.read', async () => {
    record = {
      ...base,
      officerProfile: { sourceNameId: 'name7', sourceNameRecordNumber: 20007, officerName: 'Ofc. Chen' },
    } as Citation;
    mount();
    await screen.findByRole('region', { name: 'Officer or complainant' });
    expect(screen.queryByText(/Name record #20007/)).toBeNull();
    await modify();
    expect(screen.queryByRole('combobox', { name: /Take the officer from/ })).toBeNull();
    expect(screen.queryByText(/Name record #20007/)).toBeNull();
    await userEvent.type(screen.getByRole('textbox', { name: 'Title' }), 'Sgt.');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    // Kept as read.
    expect(saved[0]).toMatchObject({ officerProfile: { sourceNameId: 'name7', sourceNameRecordNumber: 20007 } });
  });

  it('edits the docket and page only where the state has its own printed form', async () => {
    settings.hasStateCitationForm = false;
    mount();
    // The record holds a docket number from before: shown, read only.
    await screen.findByRole('region', { name: 'State form fields' });
    await modify();
    expect(screen.getByRole('textbox', { name: 'Docket number' })).toHaveAttribute('readonly');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ texasDetails: { docketNumber: 'D-1', pageNumber: null } });
  });

  it('shows no state form fields outside such a state when the record holds none', async () => {
    settings.hasStateCitationForm = false;
    record = { ...base, texasDetails: null } as Citation;
    mount();
    await screen.findByRole('region', { name: 'Vehicle' });
    expect(screen.queryByRole('region', { name: 'State form fields' })).toBeNull();
    expect(screen.queryByText('Docket number')).toBeNull();
  });

  it('asks about a demand for an earlier hearing only where the state’s law lets it lift the minimum days', async () => {
    mount();
    const court = await screen.findByRole('region', { name: 'Court appearance' });
    expect(within(court).queryByText(/earlier hearing/)).toBeNull();
    await modify();
    expect(screen.queryByRole('checkbox', { name: /earlier hearing/ })).toBeNull();
  });

  it('records the demand for an earlier hearing where the state’s law lets it', async () => {
    settings.citationMinimumWaivedOnEarlierHearingDemand = true;
    mount();
    await modify();
    await userEvent.click(screen.getByRole('checkbox', { name: 'Defendant demanded an earlier hearing' }));
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ offenseDetails: { defendantDemandedEarlierHearing: true } });
  });

  it('names the zone a court appearance was recorded in only when it is not the agency’s', async () => {
    record = { ...base, courtAppearanceZone: 'CST' } as Citation;
    const { unmount } = mount();
    await modify();
    // The agency's own zone needs no sentence: the field names it beside the time.
    expect(dateTimeParts('Court appearance date and time').time).toHaveAccessibleDescription(/^C[SD]T/);
    expect(screen.queryByText(/Recorded in/)).toBeNull();
    unmount();
    record = { ...base, courtAppearanceZone: 'EST' } as Citation;
    mount();
    await modify();
    expect(dateTimeParts('Court appearance date and time').date).toHaveAccessibleDescription(
      'Recorded in EST. A changed time is entered on this agency’s clock.',
    );
    // The name beside the time agrees with the note: 9:00 EST is never shown as 9:00 CST.
    expect(dateTimeParts('Court appearance date and time').time).toHaveAccessibleDescription(/^EST /);
  });

  it('shows the issue time under the zone it was recorded in', async () => {
    record = { ...base, issuedAtZone: 'EST' } as Citation;
    mount();
    await modify();
    expect(dateTimeParts('Issue date and time').time).toHaveAccessibleDescription(/^EST .*Recorded in EST\./);
  });

  it('enters a changed court appearance as typed, on the agency’s clock', async () => {
    mount();
    await modify();
    expect(dateTimeParts('Court appearance date and time').time).toHaveAccessibleDescription(/^C[SD]T/);
    setDateTime('Court appearance date and time', '2027-01-05T0830');
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      entryTimeZoneId: 'America/Chicago',
      offenseDetails: { courtAppearanceDateTime: '2027-01-05T08:30:00' },
    });
  });
});

describe('charges and incidents, staged in Modify and sent with the save', () => {
  beforeEach(() => {
    user = {
      userId: 'me',
      permissions: ['citation.read', 'citation.write', 'picklist.read', 'charge.read', 'incident.read'],
    };
    record = base;
    saved.length = 0;
    saveAnswer = undefined;
    acquired = 0;
    courtRequired = false;
    inEffectAsked.length = 0;
    linksReadFails = false;
    incidentUnderReview = false;
    chargesRead = [linkedCharge('c1', 'Running a red light')];
    incidentsRead = [linkedIncident(incA, '26-000111', 10011)];
  });

  async function modify() {
    const view = mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    return view;
  }
  async function addSpeeding() {
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'speed');
    await screen.findByRole('option', { name: /Speeding/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await within(screen.getByRole('region', { name: 'Charges' })).findByText('To be added on save');
  }
  async function link222() {
    await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '222');
    await screen.findByRole('option', { name: /26-000222/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    await within(screen.getByRole('region', { name: 'Incidents' })).findByText('To be linked on save');
  }

  it('asks before a save that would leave out text typed in the charge box, each edit anew', async () => {
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'x');
    await save();
    expect(await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' })).toBeInTheDocument();
    expect(saved).toHaveLength(0);
    await userEvent.click(screen.getByRole('button', { name: 'Save without it' }));
    await waitFor(() => expect(saved).toHaveLength(1));
    // The box of the next edit is a new one: the same words are asked about again.
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await userEvent.type(await screen.findByRole('combobox', { name: 'Add a charge' }), 'x');
    await save();
    expect(await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' })).toBeInTheDocument();
    expect(saved).toHaveLength(1);
  });

  it('asks about typed charge text before Issue, with nothing else unsaved', async () => {
    await modify();
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Issue…' }));
    expect(await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' })).toBeInTheDocument();
    expect(saved).toHaveLength(0);
    await userEvent.click(screen.getByRole('button', { name: 'Save without it' }));
    await waitFor(() => expect(saved).toHaveLength(1));
    // The lock is kept for the Issue, pressed again.
    expect(screen.getByRole('combobox', { name: 'Add a charge' })).toBeInTheDocument();
  });

  it('adds a charge and links an incident in Modify, saved together with every other part as read', async () => {
    const { container } = await modify();
    await addSpeeding();
    await link222();
    expect((await axe(container)).violations).toEqual([]);
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      chargeIdsToAdd: ['c2'],
      chargeIdsToRemove: [],
      incidentIdsToAdd: [incB],
      incidentIdsToRemove: [],
      description: 'Speeding',
      citationNum: 'CT-1',
      expectedVersion: 'v7',
      officerProfile: { officerName: 'Ofc. Chen' },
      vehicle: { plateNumber: 'ABC1234' },
    });
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    // The edit is over and nothing stays staged.
    expect(screen.queryByText('To be added on save')).toBeNull();
    expect(screen.queryByText('To be linked on save')).toBeNull();
  });

  it('unlinks an incident and removes a charge, sending both', async () => {
    await modify();
    await userEvent.click(await screen.findByRole('button', { name: 'Remove Running a red light' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Unlink 26-000111' }));
    expect(screen.getByText('To be removed on save')).toBeInTheDocument();
    expect(screen.getByText('To be unlinked on save')).toBeInTheDocument();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      chargeIdsToAdd: [],
      chargeIdsToRemove: ['c1'],
      incidentIdsToAdd: [],
      incidentIdsToRemove: [incA],
    });
  });

  it('drops a staged add someone else linked meanwhile, and a remove no longer linked', async () => {
    await modify();
    await addSpeeding();
    await link222();
    await userEvent.click(screen.getByRole('button', { name: 'Remove Running a red light' }));
    await userEvent.click(screen.getByRole('button', { name: 'Unlink 26-000111' }));
    // Another user, meanwhile: Speeding added and the red light removed; 26-000222 linked and 26-000111 unlinked.
    chargesRead = [linkedCharge('c2', 'Speeding')];
    incidentsRead = [linkedIncident(incB, '26-000222', 10022)];
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
    });
  });

  it('undoes a staged removal, keeping focus on the row, and sends nothing for it', async () => {
    await modify();
    await userEvent.click(await screen.findByRole('button', { name: 'Remove Running a red light' }));
    await waitFor(() => expect(document.getElementById('citation-charge-c1')).toHaveFocus());
    expect(screen.getByText('Running a red light will be removed on save.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Undo removal of Running a red light' }));
    await waitFor(() => expect(document.getElementById('citation-charge-c1')).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Unlink 26-000111' }));
    await userEvent.click(screen.getByRole('button', { name: 'Undo unlink of 26-000111' }));
    await waitFor(() => expect(document.getElementById(`citation-incident-${incA}`)).toHaveFocus());
    expect(screen.queryByText(/To be (removed|unlinked) on save/)).toBeNull();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ chargeIdsToRemove: [], incidentIdsToRemove: [] });
  });

  it('asks before releasing when only links are staged, and discards them on the user’s word', async () => {
    await modify();
    await link222();
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Release without saving?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Discard changes' }));
    expect(await screen.findByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    expect(screen.queryByText('To be linked on save')).toBeNull();
    expect(saved).toHaveLength(0);
  });

  it('renews the lock when the user only searches and stages links', async () => {
    await modify();
    // A third of the lock's timeout has passed since it was taken: the next input renews it (useRecordLock).
    const start = Date.now();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(start + 250_000);
    try {
      const before = renewals;
      await userEvent.type(screen.getByRole('combobox', { name: 'Link an incident' }), '2');
      await waitFor(() => expect(renewals).toBe(before + 1));
      // Staging alone, once another third has passed.
      clock.mockReturnValue(start + 500_000);
      await screen.findByRole('option', { name: /26-000222/ });
      await userEvent.keyboard('{ArrowDown}{Enter}');
      await waitFor(() => expect(renewals).toBe(before + 2));
      // And typing in the charge search.
      clock.mockReturnValue(start + 750_000);
      await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 's');
      await waitFor(() => expect(renewals).toBe(before + 3));
    } finally {
      clock.mockRestore();
    }
  });

  it('keeps the version the edit began from once only links are staged', async () => {
    await modify();
    await link222();
    // A newer read arrives (someone saved while this user's lock had lapsed): the edit still began from v7.
    record = { ...record, version: 'v9' };
    await act(() => client.invalidateQueries({ queryKey: ['citations', 'detail', id] }));
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ expectedVersion: 'v7', incidentIdsToAdd: [incB] });
  });

  it('drops a staged link someone else made once the edit ends unsaved, and keeps one still to do', async () => {
    saveAnswer = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' });
    await modify();
    await link222();
    await addSpeeding();
    await save();
    expect(await screen.findByText(/This citation changed since you began editing/)).toBeInTheDocument();
    // The edit ended: what is staged stays, read only, as unsaved work.
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
    // Another user linked 26-000222 meanwhile; Speeding is still not on the citation.
    incidentsRead = [...incidentsRead, linkedIncident(incB, '26-000222', 10022)];
    await act(() => client.invalidateQueries({ queryKey: ['citations', 'detail', id] }));
    await waitFor(() =>
      expect(within(screen.getByRole('region', { name: 'Incidents' })).getAllByRole('listitem')).toHaveLength(2),
    );
    expect(screen.getByText('To be added on save')).toBeInTheDocument();
    // Then they unlinked it again: the link made meanwhile was not this user's to do, so it is not staged again.
    incidentsRead = incidentsRead.filter((l) => l.incidentId !== incB);
    await act(() => client.invalidateQueries({ queryKey: ['citations', 'detail', id] }));
    await waitFor(() =>
      expect(within(screen.getByRole('region', { name: 'Incidents' })).getAllByRole('listitem')).toHaveLength(1),
    );
    expect(screen.queryByText('To be linked on save')).toBeNull();
    expect(screen.getByText('To be added on save')).toBeInTheDocument();
  });

  it('sends nothing when the links cannot be read again before the save', async () => {
    await modify();
    await link222();
    linksReadFails = true;
    await save();
    expect(await screen.findByText(/Could not save the citation/)).toBeInTheDocument();
    expect(saved).toHaveLength(0);
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
  });

  it('says which staged link waits for review when the server refuses one for review', async () => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'incident.review.pending',
      title: 'Incident under review',
      detail: "This report is waiting for review, so it can't be changed.",
    });
    incidentUnderReview = true;
    await modify();
    await link222();
    await save();
    const incidents = screen.getByRole('region', { name: 'Incidents' });
    expect(await within(incidents).findByText(/Waiting for review: 26-000222/)).toBeInTheDocument();
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
  });

  it('names an incident the refusal is about by its number when it is not listed', async () => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'incident.link.archived',
      title: 'Incident not linkable',
      detail: 'This incident has been archived.',
      incidentId: 'dddd0000-0000-4000-8000-000000000004',
      incidentRecordNumber: 10044,
    });
    await modify();
    await link222();
    await save();
    const incidents = screen.getByRole('region', { name: 'Incidents' });
    expect(
      await within(incidents).findByText(/The incident links were not saved: Incident 10044 is archived/),
    ).toBeInTheDocument();
  });

  it.each([
    ['charge.read', 'Charges', 'Incidents'],
    ['incident.read', 'Incidents', 'Charges'],
  ])('with only %s, renders the %s section and not the %s one', async (permission, shown, hidden) => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read', permission] };
    await modify();
    expect(screen.getByRole('region', { name: shown })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: hidden })).toBeNull();
  });

  it('shows the incident refusal as the save’s own error to a role without the Incidents section', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read', 'charge.read'] };
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'incident.link.voided',
      title: 'Incident not linkable',
      detail: 'This incident has been voided.',
    });
    await modify();
    await save();
    expect(await screen.findByText(/This incident has been voided/)).toBeInTheDocument();
    expect(screen.getByText(/Could not save the citation/)).toBeInTheDocument();
  });

  it.each([
    ['incident.link.voided', 'This incident has been voided.', 'Voided'],
    ['incident.link.archived', 'This incident has been archived.', 'Archived'],
  ])('shows a %s refusal on the Incidents section, naming the incident, with all kept', async (code, detail, why) => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code,
      title: 'Incident not linkable',
      detail,
      incidentId: incB,
      incidentRecordNumber: 10022,
    });
    await modify();
    await addSpeeding();
    await link222();
    await save();
    const incidents = screen.getByRole('region', { name: 'Incidents' });
    expect(await within(incidents).findByText(new RegExp(detail))).toBeInTheDocument();
    expect(
      within(incidents).getByText(new RegExp(`The incident links were not saved: 26-000222 is ${why.toLowerCase()}`)),
    ).toBeInTheDocument();
    expect(within(incidents).getByText(`${why}: the link was refused`)).toBeInTheDocument();
    await waitFor(() => expect(document.getElementById('citation-incidents-title')).toHaveFocus());
    // Everything staged is kept, and the edit goes on.
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
    expect(screen.getByText('To be added on save')).toBeInTheDocument();
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.queryByText(/Could not save the citation/)).toBeNull();
  });

  it('shows on the Incidents section that a victim hidden on a field contact keeps the citation on one', async () => {
    const detail = 'Only a user who may see the victim’s name can take the citation off it.';
    saveAnswer = new ApiProblem(422, { status: 422, code: 'citation.pseudonym', title: 'Refused', detail });
    await modify();
    await link222();
    await save();
    const incidents = screen.getByRole('region', { name: 'Incidents' });
    expect(await within(incidents).findByText(new RegExp(detail))).toBeInTheDocument();
    expect(within(incidents).getByText(/The incident links were not saved/)).toBeInTheDocument();
    // Everything staged is kept.
    expect(screen.getByText('To be linked on save')).toBeInTheDocument();
    expect(screen.queryByText(/Could not save the citation/)).toBeNull();
  });

  it('shows a charge not in effect on the issue date on the Charges section, in the server’s words', async () => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'charge.not-in-effect',
      title: 'Charge not in effect',
      detail: '"Speeding" was in effect from 2027-01-01, not on 2026-11-20, the date of the citation.',
    });
    await modify();
    await addSpeeding();
    await save();
    const charges = screen.getByRole('region', { name: 'Charges' });
    expect(await within(charges).findByText(/was in effect from 2027-01-01/)).toBeInTheDocument();
    expect(within(charges).getByText(/The charges were not saved/)).toBeInTheDocument();
    expect(screen.getByText('To be added on save')).toBeInTheDocument();
    expect(screen.queryByText(/Could not save the citation/)).toBeNull();
  });

  it('warns, as the server answers, about a charge not in effect on a changed issue date', async () => {
    await modify();
    await waitFor(() => expect(inEffectAsked).toContainEqual({ on: '2026-11-20', ids: ['c1'] }));
    expect(screen.queryByText(/Not in effect/)).toBeNull();
    setDateTime('Issue date and time', '2026-11-21T10:00');
    expect(await screen.findByText(/Not in effect on Nov 21, 2026/)).toBeInTheDocument();
  });

  it('renders no Charges section without charge.read and no Incidents section without incident.read', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    await modify();
    expect(screen.queryByRole('region', { name: 'Charges' })).toBeNull();
    expect(screen.queryByRole('region', { name: 'Incidents' })).toBeNull();
    expect(screen.queryByRole('combobox', { name: 'Add a charge' })).toBeNull();
    expect(screen.queryByRole('combobox', { name: 'Link an incident' })).toBeNull();
    await save();
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
    });
  });

  it('offers no staging in read mode', async () => {
    mount();
    const charges = await screen.findByRole('region', { name: /Charges/ });
    expect(await within(charges).findByText('Running a red light')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: '26-000111' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Remove|^Unlink/ })).toBeNull();
    expect(screen.queryByRole('combobox', { name: /Add a charge|Link an incident/ })).toBeNull();
  });
});

describe('issue and delete', () => {
  beforeEach(() => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'citation.delete', 'picklist.read'] };
    record = base;
    saved.length = 0;
    saveAnswer = undefined;
    issueAnswer = undefined;
    deleteAnswer = undefined;
    checkProblems = [];
    calls.length = 0;
    navigated.length = 0;
    blockedAtNavigate.length = 0;
    atDelete = undefined;
    subReads = 0;
    citationReads = 0;
    acquired = 0;
    courtRequired = false;
  });

  async function modify() {
    const view = mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    return view;
  }
  const issueButton = () => screen.queryByRole('button', { name: 'Issue…' });

  it('offers Issue only in Modify, on a pending citation, to a role that may write', async () => {
    mount();
    await screen.findByRole('button', { name: /^Modify/ });
    expect(issueButton()).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    expect(issueButton()).toBeInTheDocument();
  });

  it('offers neither Issue nor Delete on an issued citation, even while correcting it', async () => {
    record = { ...base, isIssued: true };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Correct issued citation…/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' })).getByRole('button', {
        name: 'Continue',
      }),
    );
    await screen.findByText(/You are editing/);
    expect(issueButton()).toBeNull();
    expect(screen.queryByRole('button', { name: /^Delete/ })).toBeNull();
  });

  it('issues after asking, with the fresh check’s problems, then releases the lock and reads the record again', async () => {
    const { container } = await modify();
    checkProblems = [{ code: 'DefendantAddress', message: 'The defendant’s address is missing.' }];
    await userEvent.click(issueButton() as HTMLElement);
    const dialog = await screen.findByRole('alertdialog', { name: 'Issue citation CT-1?' });
    expect(within(dialog).getByText(/cannot be set back to pending/)).toBeInTheDocument();
    expect(within(dialog).getByText('The defendant’s address is missing.')).toBeInTheDocument();
    // The dialog is portalled out of the screen's container: the page and the dialog both.
    expect((await axe(container)).violations).toEqual([]);
    expect((await axe(dialog)).violations).toEqual([]);
    const readsBefore = citationReads;
    await userEvent.click(within(dialog).getByRole('button', { name: 'Issue' }));
    expect(await screen.findByText('Issued.')).toBeInTheDocument();
    expect(calls).toEqual(['issue', 'release']);
    // Nothing was unsaved: no save before it.
    expect(saved).toHaveLength(0);
    await waitFor(() => expect(citationReads).toBeGreaterThan(readsBefore));
    expect(screen.queryByText(/You are editing/)).toBeNull();
  });

  it('saves unsaved changes first, under the lock, and lists the check read after that save', async () => {
    await modify();
    // The check before the save would have named the court; the one after it names only the address.
    checkProblems = [{ code: 'CourtName', message: 'The court is missing.' }];
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' at night');
    checkProblems = [{ code: 'DefendantAddress', message: 'The defendant’s address is missing.' }];
    await userEvent.click(issueButton() as HTMLElement);
    const dialog = await screen.findByRole('alertdialog', { name: 'Issue citation CT-1?' });
    expect(saved).toHaveLength(1);
    expect(saved[0]).toMatchObject({ description: 'Speeding at night' });
    // The save kept the lock: Issue is sent under it.
    expect(calls).toEqual([]);
    expect(within(dialog).getByText('The defendant’s address is missing.')).toBeInTheDocument();
    expect(within(dialog).queryByText('The court is missing.')).toBeNull();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Issue' }));
    expect(await screen.findByText('Issued.')).toBeInTheDocument();
    expect(calls).toEqual(['issue', 'release']);
  });

  it('takes the Issue question away when the lock lapses behind it, issuing nothing', async () => {
    await modify();
    await userEvent.click(issueButton() as HTMLElement);
    await screen.findByRole('alertdialog', { name: 'Issue citation CT-1?' });
    // The lock's timeout passes while the question is open (the countdown checks each second).
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 700_000);
    try {
      await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull(), { timeout: 3000 });
    } finally {
      clock.mockRestore();
    }
    expect(screen.queryByText(/You are editing/)).toBeNull();
    expect(calls).toEqual([]);
  });

  it('sends no Issue when the save before it fails, showing the save’s error and keeping the edit', async () => {
    saveAnswer = new ApiProblem(422, {
      status: 422,
      code: 'record.voided',
      title: 'Refused',
      detail: 'Refused by the server.',
    });
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' at night');
    await userEvent.click(issueButton() as HTMLElement);
    expect(await screen.findByText(/Refused by the server/)).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(calls).toEqual([]);
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Speeding at night');
  });

  it('puts a refused Issue’s problems in the checklist in the server’s words, with focus there, issuing nothing', async () => {
    issueAnswer = new ApiProblem(422, {
      status: 422,
      code: 'citation.issue.incomplete',
      title: 'Not ready',
      problems: [{ code: 'DefendantName', message: 'The server says the defendant’s name is missing.' }],
    });
    await modify();
    await userEvent.click(issueButton() as HTMLElement);
    const dialog = await screen.findByRole('alertdialog', { name: 'Issue citation CT-1?' });
    const readsBefore = citationReads;
    await userEvent.click(within(dialog).getByRole('button', { name: 'Issue' }));
    const checklist = await screen.findByRole('region', { name: 'Issue checklist' });
    expect(within(checklist).getByText('The citation was not issued')).toBeInTheDocument();
    // The citation is read again, so its lock and actions follow the server.
    await waitFor(() => expect(citationReads).toBeGreaterThan(readsBefore));
    expect(within(checklist).getByText('The server says the defendant’s name is missing.')).toBeInTheDocument();
    await waitFor(() => expect(document.getElementById('citation-checklist')).toHaveFocus());
    expect(screen.queryByText('Issued.')).toBeNull();
    expect(record.isIssued).toBe(false);
    // Still editing, under the lock.
    expect(calls).toEqual(['issue']);
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    // A newer check (after a save, say) replaces the refusal's words with its own.
    checkProblems = [{ code: 'Court', message: 'Court is missing.' }];
    await act(() => client.invalidateQueries({ queryKey: ['citations', 'detail', id, 'issue-check'] }));
    await waitFor(() => expect(within(checklist).queryByText('The citation was not issued')).toBeNull());
    expect(within(checklist).getByText(/Court is missing/)).toBeInTheDocument();
  });

  it('deletes a pending citation after asking and leads to the list, which says so', async () => {
    const { container } = mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Delete…' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete this pending citation?' });
    expect((await axe(container)).violations).toEqual([]);
    expect((await axe(dialog)).violations).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(navigated).toHaveLength(1));
    expect(calls).toEqual(['delete']);
    expect(navigated[0]).toMatchObject({ to: '/citations', state: { citationDeleted: { id, recordNumber: 40001 } } });
  });

  it('lets its own lock go first while editing, then deletes, and reads nothing of the citation after', async () => {
    // A role that reads the linked incidents, charges and narratives too, so their reads are gated as well.
    user = { ...user, permissions: [...user.permissions, 'incident.read', 'charge.read', 'records.read'] };
    await modify();
    // The issue check, the linked incidents and charges, and the narratives.
    expect(subReads).toBeGreaterThanOrEqual(4);
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' at night');
    await userEvent.click(screen.getByRole('button', { name: 'Delete…' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete this pending citation?' });
    expect(within(dialog).getByText(/Your unsaved changes are discarded/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(navigated).toHaveLength(1));
    expect(calls).toEqual(['release', 'delete']);
    // Sent once the tab has left edit mode (a write in edit mode renews the lock first, which is gone), and marked first.
    expect(atDelete).toEqual({ editing: false, marked: true });
    expect(saved).toHaveLength(0);
    const readsAfter = citationReads;
    const subReadsAfter = subReads;
    // A refetch the release asked for, or a focus, reads nothing of the deleted citation.
    await act(() => client.invalidateQueries());
    expect(citationReads).toBe(readsAfter);
    expect(subReads).toBe(subReadsAfter);
  });

  it('lets go of this user’s lock held in another tab before deleting', async () => {
    record = { ...base, isLocked: true, lockedByUserId: 'me' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Delete…' }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Delete this pending citation?' })).getByRole('button', {
        name: 'Delete',
      }),
    );
    await waitFor(() => expect(navigated).toHaveLength(1));
    expect(calls).toEqual(['release', 'delete']);
  });

  it('discards values left from an edit that ended unsaved, so the list opens without asking to leave', async () => {
    await modify();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    saveAnswer = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' });
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await screen.findByText('This citation changed since you began editing');
    expect(shouldBlock?.()).toBe(true);
    calls.length = 0;
    await userEvent.click(screen.getByRole('button', { name: 'Delete…' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Delete this pending citation?' });
    expect(within(dialog).getByText(/Your unsaved changes are discarded/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(navigated).toHaveLength(1));
    expect(calls).toEqual(['delete']);
    expect(blockedAtNavigate).toEqual([false]);
  });

  it('answers Back to a citation deleted here as not found, and Try again reads it again', async () => {
    const view = mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Delete…' }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Delete this pending citation?' })).getByRole('button', {
        name: 'Delete',
      }),
    );
    await waitFor(() => expect(navigated).toHaveLength(1));
    view.unmount();
    // Back: the same tab's cache, with the citation's record gone from it and the mark still set.
    const reads = citationReads;
    render(
      <QueryClientProvider client={client}>
        <CitationScreen id={id} />
      </QueryClientProvider>,
    );
    expect(await screen.findByRole('heading', { name: 'Citation not found' })).toBeInTheDocument();
    expect(screen.getByText(/This citation was deleted here/)).toBeInTheDocument();
    expect(citationReads).toBe(reads);
    // Restored elsewhere meanwhile: Try again reads it.
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText(/Speeding/)).toBeInTheDocument();
    expect(citationReads).toBeGreaterThan(reads);
  });

  it('shows the server’s refusal of a delete as worded and reads the citation again', async () => {
    deleteAnswer = new ApiProblem(422, {
      status: 422,
      code: 'citation.delete.not-draft',
      title: 'Refused',
      detail: 'Only a pending citation can be deleted.',
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Delete…' }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Delete this pending citation?' })).getByRole('button', {
        name: 'Delete',
      }),
    );
    expect(await screen.findByText(/Only a pending citation can be deleted/)).toBeInTheDocument();
    await waitFor(() => expect(document.getElementById('citation-action-result')).toHaveFocus());
    expect(navigated).toHaveLength(0);
    const before = citationReads;
    await act(() => client.invalidateQueries({ queryKey: ['citations', 'detail', id], exact: true }));
    expect(citationReads).toBeGreaterThan(before);
  });

  it('offers no Delete under another user’s lock, or without citation.delete', async () => {
    record = { ...base, isLocked: true, lockedByUserId: 'someone' };
    const view = mount();
    await screen.findByText(/Speeding/);
    expect(screen.queryByRole('button', { name: 'Delete…' })).toBeNull();
    view.unmount();
    record = base;
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    mount();
    await screen.findByRole('button', { name: /^Modify/ });
    expect(screen.queryByRole('button', { name: 'Delete…' })).toBeNull();
  });
});

describe('narratives, changed while the citation is edited', () => {
  beforeEach(() => {
    user = {
      userId: 'me',
      permissions: ['citation.read', 'citation.write', 'picklist.read', 'records.read', 'records.write'],
    };
    record = base;
    acquired = 0;
    settings.citationCorrectionReasonRequired = true;
  });

  it('offers Add on a pending citation only in Modify, and says to press Modify before', async () => {
    mount();
    const card = await screen.findByRole('region', { name: 'Narratives' });
    expect(
      await within(card).findByText(/No narratives on this citation yet\. Press Modify to add one\./),
    ).toBeInTheDocument();
    expect(within(card).queryByRole('form', { name: 'Add a narrative' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    expect(await within(card).findByRole('form', { name: 'Add a narrative' })).toBeInTheDocument();
  });

  it('offers Add on an issued citation while it is corrected, and the warnings say how those changes are kept', async () => {
    record = { ...base, isIssued: true };
    mount();
    const card = await screen.findByRole('region', { name: 'Narratives' });
    // The action is "Correct issued citation…", so the empty list does not point to a Modify.
    expect(await within(card).findByText(/No narratives on this citation yet\./)).toBeInTheDocument();
    expect(within(card).queryByText(/Press Modify/)).toBeNull();
    await userEvent.click(await screen.findByRole('button', { name: /Correct issued citation…/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' });
    expect(within(dialog).getByText(/Its narratives can be changed while you correct it/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Continue' }));
    await screen.findByText(/You are editing/);
    expect(screen.getByText(/asks for no\s+reason and is not listed in the corrections/)).toBeInTheDocument();
    expect(await within(card).findByRole('form', { name: 'Add a narrative' })).toBeInTheDocument();
  });

  it('renews the citation’s lock while the user types a narrative', async () => {
    mount();
    const card = await screen.findByRole('region', { name: 'Narratives' });
    await userEvent.click(screen.getByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    const add = await within(card).findByRole('form', { name: 'Add a narrative' });
    // A third of the lock's timeout has passed: typing the narrative renews it, as typing in the form would.
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 250_000);
    try {
      const before = renewals;
      await userEvent.type(within(add).getByRole('textbox', { name: /^Narrative/ }), 'S');
      await waitFor(() => expect(renewals).toBe(before + 1));
    } finally {
      clock.mockRestore();
    }
  });

  it('offers no narrative change without records.write, however the citation is edited', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read', 'records.read'] };
    mount();
    const card = await screen.findByRole('region', { name: 'Narratives' });
    await within(card).findByText(/No narratives on this citation yet\./);
    expect(within(card).queryByText(/Press Modify/)).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    expect(within(card).queryByRole('form', { name: 'Add a narrative' })).toBeNull();
  });
});
