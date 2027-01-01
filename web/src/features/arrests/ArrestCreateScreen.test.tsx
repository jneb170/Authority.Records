// The new-arrest screen with its API replaced: what is sent, and that nothing is ever created twice.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { setDateTime } from '../../test/dateTime';
import { recentForm, recentRecord } from '../../test/recentFields';
import { juvenileCustodyAnswers } from './custodyForm';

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
  juvenileCustodyUnderAge: 17,
};
let user = { userId: 'me', permissions: [] as string[] };
const navigate = vi.fn();
/** The leave guard the screen set up, to ask it as a navigation would. */
let blocker: { shouldBlockFn: () => boolean } | undefined;
const posted: unknown[] = [];
const saved: unknown[] = [];
const custodySaved: unknown[] = [];
let custodyAnswer: unknown;
/** The date of birth of the one person the name search finds. */
let bornOn: string | null = null;
let postAnswer: unknown;
let saveAnswer: unknown;
/** The agency's own jails (BookingFacility). */
let jails: { id: string; value: string; label: string }[] = [];
/** The agency's ArrestType picklist setting: whether it requires a type. */
let typeRequired = false;
const created = {
  id: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
  recordNumber: 30009,
  nameId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
  arrestedAt: '2026-11-20T14:30:00',
  arrestNum: 'AR-9',
  locationId: null,
  primaryIncidentId: 'aaaa0000-0000-4000-8000-000000000001',
  version: 'v1',
};

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, search }: { children: ReactNode; search?: object }) => (
    <a href="/app/x" data-search={JSON.stringify(search)}>
      {children}
    </a>
  ),
  useBlocker: (options: { shouldBlockFn: () => boolean }) => {
    blocker = options;
    return { status: 'idle' };
  },
  useNavigate: () => navigate,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  fromIncidentQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id],
    queryFn: () =>
      Promise.resolve({
        id,
        recordNumber: 10011,
        status: fromIncidentStatus,
        details: { incidentNum: '26-000111' },
        reviewStatus: fromIncidentReview,
      }),
  }),
  nameSearchQuery: (term: string) => ({
    queryKey: ['names', 'search', term],
    queryFn: () =>
      Promise.resolve({
        items: [
          {
            id: created.nameId,
            recordNumber: 10050,
            lastOrBusinessName: 'Roe',
            firstName: 'Rick',
            dateOfBirth: bornOn,
          },
        ],
      }),
    enabled: term.length > 0,
  }),
  arrestIncidentsQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'incidents'],
    queryFn: () => Promise.resolve([{ incidentId: created.primaryIncidentId }]),
  }),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () =>
      Promise.resolve(
        type === 'BookingFacility'
          ? jails
          : type === 'JuvenileProcessingOffice'
            ? [{ id: 'office-1', value: 'Station', label: 'Juvenile Office, Room 114' }]
            : [{ id: 't1', value: 'OnView', label: 'On view' }],
      ),
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  picklistSettingQuery: (type: string) => ({
    queryKey: ['setting', type, typeRequired],
    queryFn: () => Promise.resolve({ picklistType: type, isRequired: typeRequired }),
  }),
  postArrest: (body: unknown) => {
    posted.push(body);
    return postAnswer instanceof Error ? Promise.reject(postAnswer) : Promise.resolve(postAnswer);
  },
  saveArrest: (_id: string, body: unknown) => {
    saved.push(body);
    return saveAnswer instanceof Error ? Promise.reject(saveAnswer) : Promise.resolve(saveAnswer);
  },
  saveArrestCustody: (_id: string, body: unknown) => {
    custodySaved.push(body);
    return custodyAnswer instanceof Error ? Promise.reject(custodyAnswer) : Promise.resolve(undefined);
  },
}));

/** The in-effect requests (GET /charges/in-effect), as { on, ids }. */
const inEffectAsked: { on: string; ids: readonly string[] }[] = [];
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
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
          // A first-list row: its raw dates start after the arrest, but the server counts it as in effect.
          effectiveFrom: '2027-09-01',
          effectiveTo: null,
        },
      ]),
  }),
  // The server's rule: Theft (c2) was not in effect on Nov 21, 2026 only.
  chargesInEffectQuery: (on: string, ids: readonly string[]) => ({
    queryKey: ['charges', 'in-effect', on, [...ids]],
    queryFn: () => {
      inEffectAsked.push({ on, ids: [...ids] });
      return Promise.resolve(ids.map((id) => ({ chargeId: id, inEffect: !(id === 'c2' && on === '2026-11-21') })));
    },
  }),
}));

const { ArrestCreateScreen } = await import('./ArrestCreateScreen');
const { arrestTypeDraftWarning } = await import('./arrestForm');
const { peekHandover } = await import('./handover');

let client: QueryClient;
let recent: ReturnType<typeof recentForm>;
/** The status of the incident a new arrest starts from. */
let fromIncidentStatus = 'Open';
let fromIncidentReview = 'None';

function mount(incidentId?: string) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  recent = recentForm();
  return render(
    <QueryClientProvider client={client}>
      {recent.around(<ArrestCreateScreen incidentId={incidentId} />)}
    </QueryClientProvider>,
  );
}

async function chooseArrestee() {
  await userEvent.type(screen.getByRole('combobox', { name: /^Arrestee/ }), 'Roe');
  await screen.findByRole('option', { name: /Roe, Rick/ });
  await userEvent.keyboard('{ArrowDown}{Enter}');
  await screen.findByText(/Details are copied from the name record/);
}

describe('a new arrest', () => {
  beforeEach(() => {
    inEffectAsked.length = 0;
    fromIncidentStatus = 'Open';
    fromIncidentReview = 'None';
    posted.length = 0;
    saved.length = 0;
    custodySaved.length = 0;
    custodyAnswer = undefined;
    bornOn = null;
    jails = [{ id: 'jail-1', value: 'City', label: 'Plano City Jail' }];
    navigate.mockClear();
    postAnswer = created;
    saveAnswer = created;
    typeRequired = false;
    user = {
      userId: 'me',
      permissions: ['arrest.read', 'arrest.write', 'name.read', 'incident.read', 'charge.read', 'picklist.read'],
    };
  });

  it('asks for the arrestee in the error summary, and passes axe', async () => {
    const { container } = mount();
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    expect(await screen.findAllByText('Choose the arrestee.')).not.toHaveLength(0);
    expect(posted).toHaveLength(0);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('warns, without blocking, where the agency requires an arrest type: finalizing asks for it (usability item 7)', async () => {
    typeRequired = true;
    mount();
    expect(await screen.findByText(arrestTypeDraftWarning)).toBeInTheDocument();
    await chooseArrestee();
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ nameId: created.nameId });
    // No type chosen: nothing beyond what the create takes, so no second step.
    expect(saved).toHaveLength(0);
    expect(screen.queryByText('Choose the arrest type.')).toBeNull();
  });

  it('creates from an incident, which is the primary, then opens the arrest, which leads back to it', async () => {
    mount(created.primaryIncidentId);
    // Create waits for the incident, so the arrest is never created without it unawares.
    expect(screen.getByRole('button', { name: /^Create the arrest/ })).toBeDisabled();
    expect(await screen.findByText('Primary')).toBeInTheDocument();
    await chooseArrestee();
    // Something entered: leaving now would ask first.
    expect(blocker?.shouldBlockFn()).toBe(true);
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({
      nameId: created.nameId,
      incidentRecordNumbers: [10011],
      primaryIncidentId: created.primaryIncidentId,
      entryTimeZoneId: 'America/Chicago',
    });
    // Nothing beyond what the create takes was entered: no second step.
    expect(saved).toHaveLength(0);
    // The record says it was created (the incident screen would say nothing) and links back to the incident.
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({ to: '/arrests/$arrestId', params: { arrestId: created.id } }),
    );
    expect(peekHandover(client, created.id)).toMatchObject({
      recordNumber: 30009,
      dropped: [],
      from: { id: created.primaryIncidentId, label: '26-000111' },
    });
    // The arrest exists: the navigation that follows is not held up by the unsaved-changes guard.
    expect(blocker?.shouldBlockFn()).toBe(false);
  });

  it('does not make an archived incident the primary, and says why, before anything is filled in', async () => {
    fromIncidentStatus = 'Archived';
    mount(created.primaryIncidentId);
    expect(await screen.findByText('Not linked to the incident you came from')).toBeInTheDocument();
    expect(screen.getByText(/26-000111 is archived, so an arrest cannot be linked to it\./)).toBeInTheDocument();
    expect(screen.queryByText('Primary')).toBeNull();
    expect(screen.getByText('Not linked to an incident yet.')).toBeInTheDocument();
  });

  it('does not make an incident waiting for review the primary either, and says why', async () => {
    fromIncidentReview = 'Pending';
    mount(created.primaryIncidentId);
    expect(
      await screen.findByText(/26-000111 is waiting for review, so an arrest cannot be linked to it until the review/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Primary')).toBeNull();
  });

  it('saves the arrest type in a second step; when that fails, opens the arrest with it staged', async () => {
    saveAnswer = new ApiProblem(400, { status: 400, code: 'validation', title: 'Invalid', detail: 'Refused.' });
    mount();
    await chooseArrestee();
    await userEvent.click(screen.getByRole('button', { name: /Arrest type/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'On view' }));
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ arrestTypeId: 't1', expectedVersion: 'v1', atTimeOfName: null });
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({
        to: '/arrests/$arrestId',
        params: { arrestId: created.id },
        search: { modify: 1 },
      }),
    );
    expect(peekHandover(client, created.id)?.unsaved).toMatchObject({ arrestTypeId: 't1' });
    // The arrest exists: it is never created again.
    expect(posted).toHaveLength(1);
  });

  it('says what each arrest type is, and saves where the person went with the jail', async () => {
    const { container } = mount();
    await chooseArrestee();
    expect(await screen.findByText(/On view: an arrest without a warrant, on probable cause\./)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Jail/ })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: /Where the person went/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Taken to jail' }));
    await userEvent.click(await screen.findByRole('button', { name: /Jail$/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Plano City Jail' }));
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(custodySaved).toHaveLength(1));
    expect(custodySaved[0]).toMatchObject({
      expectedVersion: null,
      answer: 'Jail',
      facilityId: 'jail-1',
      placeName: null,
    });
    // Not a part of the arrest report: no second save of it.
    expect(saved).toHaveLength(0);
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({ to: '/arrests/$arrestId', params: { arrestId: created.id } }),
    );
    expect(peekHandover(client, created.id)?.unsavedCustody).toBeUndefined();
  });

  it('hands over where the person went when that alone could not be saved, and does not open the arrest for editing', async () => {
    custodyAnswer = new ApiProblem(500, { status: 500, code: 'server-error' });
    mount();
    await chooseArrestee();
    await userEvent.click(screen.getByRole('button', { name: /Where the person went/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Held at a hospital' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Hospital' }), 'Medical City');
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(navigate.mock.calls[0]?.[0]).not.toMatchObject({ search: { modify: 1 } });
    expect(peekHandover(client, created.id)).toMatchObject({
      unsaved: undefined,
      unsavedCustody: { answer: 'Hospital', facilityId: '', placeName: 'Medical City', problem: custodyAnswer },
    });
    expect(posted).toHaveLength(1);
  });

  it('offers a juvenile’s own answers by the dates entered, and drops an answer that is not among them', async () => {
    bornOn = '2011-03-01';
    const { container } = mount();
    const where = () => screen.getByRole('button', { name: /Where the person went/ });
    await userEvent.click(where());
    await userEvent.click(await screen.findByRole('option', { name: 'Taken to jail' }));
    await chooseArrestee();
    setDateTime('Arrested at', '2026-11-20T14:30');
    expect(
      await screen.findByText(/this is a juvenile’s arrest, so jail is not among the answers/),
    ).toBeInTheDocument();
    expect(where()).toHaveTextContent('Not known yet');
    expect(screen.queryByRole('button', { name: /Jail$/ })).toBeNull();
    await userEvent.click(where());
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Not known yet',
      ...juvenileCustodyAnswers.map((a) => a.label),
    ]);
    await userEvent.click(screen.getByRole('option', { name: 'At the juvenile processing office' }));
    await userEvent.click(await screen.findByRole('button', { name: /Juvenile processing office$/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Juvenile Office, Room 114' }));
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(custodySaved).toHaveLength(1));
    expect(custodySaved[0]).toMatchObject({
      answer: 'ProcessingOffice',
      facilityId: null,
      juvenile: { processingOfficeId: 'office-1', facilityId: null },
    });
  });

  it('offers a juvenile’s answers by a charge’s offense date alone', async () => {
    // 17 at the arrest, an adult by it; 16 at the offense.
    bornOn = '2009-03-01';
    mount();
    await chooseArrestee();
    setDateTime('Arrested at', '2026-11-20T10:00');
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'theft');
    await screen.findByRole('option', { name: /Theft/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(screen.queryByText(/this is a juvenile’s arrest/)).toBeNull();
    fireEvent.change(await screen.findByLabelText('Offense date'), { target: { value: '2026-02-01' } });
    expect(await screen.findByText(/this is a juvenile’s arrest/)).toBeInTheDocument();
  });

  it('keeps an answer both have when the arrestee proves to be a juvenile', async () => {
    bornOn = '2011-03-01';
    mount();
    await userEvent.click(screen.getByRole('button', { name: /Where the person went/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Held at a hospital' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Hospital' }), 'Medical City');
    await chooseArrestee();
    expect(await screen.findByText(/this is a juvenile’s arrest/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Hospital' })).toHaveValue('Medical City');
  });

  it('keeps the answer while the date of the arrest is retyped, an adult’s and a juvenile’s', async () => {
    bornOn = '1990-03-01';
    mount();
    const where = () => screen.getByRole('button', { name: /Where the person went/ });
    await chooseArrestee();
    await userEvent.click(where());
    await userEvent.click(await screen.findByRole('option', { name: 'Taken to jail' }));
    await userEvent.click(await screen.findByRole('button', { name: /Jail$/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Plano City Jail' }));
    // The first digit of a year typed over the one there: the browser gives the year 2.
    setDateTime('Arrested at', '0002-11-20T14:30');
    expect(where()).toHaveTextContent('Not known yet');
    setDateTime('Arrested at', '2025-11-20T14:30');
    expect(where()).toHaveTextContent('Taken to jail');
    expect(screen.getByRole('button', { name: /Jail$/ })).toHaveTextContent('Plano City Jail');
  });

  it('does not send an answer that is not among those offered', async () => {
    bornOn = '2011-03-01';
    mount();
    await userEvent.click(screen.getByRole('button', { name: /Where the person went/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Taken to jail' }));
    await chooseArrestee();
    setDateTime('Arrested at', '2026-11-20T14:30');
    expect(await screen.findByText(/this is a juvenile’s arrest/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(posted).toHaveLength(1);
    expect(custodySaved).toHaveLength(0);
  });

  it('says who names the jails where the agency has none yet', async () => {
    jails = [];
    mount();
    await userEvent.click(screen.getByRole('button', { name: /Where the person went/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Taken to jail' }));
    expect(await screen.findByText(/An administrator adds them to the Booking Facility picklist/)).toBeInTheDocument();
  });

  it('asks the server whether each charge was in effect on the arrest date, and warns only when it says no', async () => {
    mount();
    setDateTime('Arrested at', '2026-11-20T10:00');
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'theft');
    await screen.findByRole('option', { name: /Theft/ });
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(await screen.findByText('Theft')).toBeInTheDocument();
    // Its raw dates would say not yet in effect; the server says it was, so there is no warning.
    await waitFor(() => expect(inEffectAsked).toContainEqual({ on: '2026-11-20', ids: ['c2'] }));
    expect(screen.queryByText(/Not in effect/)).toBeNull();
    setDateTime('Arrested at', '2026-11-21T10:00');
    expect(await screen.findByText(/Not in effect on Nov 21, 2026/)).toBeInTheDocument();
  });

  it('sends the charges with their counts and dates in the second step, checked before anything is created', async () => {
    mount();
    await chooseArrestee();
    setDateTime('Arrested at', '2026-11-20T10:00');
    for (let i = 0; i < 2; i++) {
      // The second time, it is on the arrest already with that offense date: nothing is added.
      await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'theft');
      await screen.findByRole('option', { name: /Theft/ });
      await userEvent.keyboard('{ArrowDown}{Enter}');
    }
    expect(screen.getAllByRole('textbox', { name: 'Counts' })).toHaveLength(1);
    await userEvent.click(screen.getByRole('button', { name: 'Add again Theft, charge 1, for another offense date' }));
    const dates = () => screen.getAllByLabelText('Offense date') as [HTMLElement, HTMLElement];
    fireEvent.change(dates()[1], { target: { value: '2026-11-21' } });
    await userEvent.type((screen.getAllByRole('textbox', { name: 'Counts' }) as [HTMLElement])[0], '{Backspace}2');
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    expect(
      await screen.findByRole('link', {
        name: 'Charge 2, Theft, offense date: The offense date cannot be after the date of the arrest.',
      }),
    ).toBeInTheDocument();
    expect(posted).toHaveLength(0);
    fireEvent.change(dates()[1], { target: { value: '2026-11-19' } });
    await userEvent.click(screen.getByRole('button', { name: 'Move up Theft, charge 2' }));
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(posted).toHaveLength(1);
    expect(saved[0]).toMatchObject({
      charges: [
        { chargeId: 'c2', lineId: null, counts: 1, offenseDate: '2026-11-19', familyViolence: null },
        { chargeId: 'c2', lineId: null, counts: 2, offenseDate: null, familyViolence: null },
      ],
      chargeIdsToAdd: [],
    });
  });

  it('never sends the create again when it gets no answer, and says how to check', async () => {
    postAnswer = new TypeError('Failed to fetch');
    mount();
    await chooseArrestee();
    const create = screen.getByRole('button', { name: /^Create the arrest/ });
    await userEvent.click(create);
    expect(await screen.findByText('We could not tell whether the arrest was created')).toBeInTheDocument();
    // Whatever filter the user's list starts with.
    expect(screen.getByRole('link', { name: 'Look for it in the arrests list' })).toHaveAttribute(
      'data-search',
      '{"everything":true}',
    );
    expect(create).toBeDisabled();
    // Leaving no longer claims that nothing was created.
    expect(blocker?.shouldBlockFn()).toBe(false);
    await userEvent.click(create);
    expect(posted).toHaveLength(1);
  });

  it('says the number when the role may create but not read arrests', async () => {
    postAnswer = { recordNumber: 30010 };
    user = { ...user, permissions: user.permissions.filter((p) => p !== 'arrest.read') };
    mount();
    // Without arrest.read there is no second step, so neither the type nor the charges are offered.
    expect(screen.queryByRole('button', { name: /Arrest type/ })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Charges' })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Custody' })).toBeNull();
    await chooseArrestee();
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    expect(await screen.findByText('Arrest #30010 was created')).toBeInTheDocument();
  });

  it('renders nothing about incidents without incident.read', async () => {
    user = { ...user, permissions: user.permissions.filter((p) => p !== 'incident.read') };
    mount();
    expect(screen.queryByRole('heading', { name: 'Incidents' })).toBeNull();
    expect(screen.queryByRole('combobox', { name: 'Link an incident' })).toBeNull();
  });

  describe('from the Recent panel (roadmap 5.1)', () => {
    const roe = (more?: object) => recentRecord('Name', created.nameId, 'Roe, Rick', more);

    it('takes a person as the arrestee, and is created by the same request as from the search', async () => {
      const first = mount();
      await chooseArrestee();
      await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
      await waitFor(() => expect(posted).toHaveLength(1));
      first.unmount();
      mount();
      expect(recent.offers('person')).toEqual(['Arrestee']);
      recent.use(roe(), 'Arrestee');
      expect(screen.getByText(/Details are copied from the name record/)).toBeInTheDocument();
      await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
      await waitFor(() => expect(posted).toHaveLength(2));
      // The same in all but the time, which each form starts at its own now.
      const now = { arrestedAt: expect.any(String) as string };
      expect(posted[1]).toEqual({ ...(posted[0] as object), ...now });
    });

    it('offers a juvenile’s own custody answers by the date of birth, and Undo takes the person off again', async () => {
      mount();
      recent.use(roe({ dateOfBirth: '2011-03-01' }), 'Arrestee');
      setDateTime('Arrested at', '2026-11-20T14:30');
      expect(await screen.findByText(/this is a juvenile’s arrest/)).toBeInTheDocument();
      await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
      expect(screen.queryByText(/this is a juvenile’s arrest/)).toBeNull();
      expect(screen.queryByText(/Details are copied from the name record/)).toBeNull();
      await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
      expect(posted).toHaveLength(0);
    });

    it('lets go of what was typed in the search, as a choice there does', async () => {
      mount();
      await userEvent.type(screen.getByRole('combobox', { name: /^Arrestee/ }), 'Do');
      recent.use(roe(), 'Arrestee');
      expect(screen.getByRole('combobox', { name: 'Choose another arrestee' })).toHaveValue('');
    });

    it('takes the place of another person, and Undo brings them back', async () => {
      mount();
      await chooseArrestee();
      recent.use(recentRecord('Name', 'dddddddd-cccc-4ccc-8ccc-cccccccccccc', 'Doe, John'), 'Arrestee');
      const section = screen.getByRole('region', { name: /^Arrestee/ });
      expect(section).toHaveTextContent('Doe, John is the arrestee.');
      await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
      expect(section).toHaveTextContent('Roe, Rick');
      expect(section).not.toHaveTextContent('Doe, John');
      await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
      await waitFor(() => expect(posted).toHaveLength(1));
      expect(posted[0]).toMatchObject({ nameId: created.nameId });
    });

    it('says that a person is the arrestee already, and changes nothing', async () => {
      mount();
      await chooseArrestee();
      recent.use(roe(), 'Arrestee');
      const section = screen.getByRole('region', { name: /^Arrestee/ });
      expect(section).toHaveTextContent(/Roe, Rick.* is already the arrestee\./);
      expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    });

    it('offers only what the user may choose here', () => {
      user = { ...user, permissions: ['arrest.read', 'arrest.write', 'name.read', 'location.read'] };
      const { unmount } = mount();
      expect([recent.offers('person'), recent.offers('place'), recent.offers('vehicle')]).toEqual([
        ['Arrestee'],
        ['Location'],
        [],
      ]);
      unmount();
      user = { ...user, permissions: ['arrest.read', 'arrest.write'] };
      mount();
      expect([recent.offers('person'), recent.offers('place')]).toEqual([[], []]);
    });
  });
});

describe('a charge typed and not chosen', () => {
  beforeEach(() => {
    user = {
      userId: 'me',
      permissions: ['arrest.read', 'arrest.write', 'name.read', 'incident.read', 'charge.read', 'picklist.read'],
    };
    posted.length = 0;
  });

  it('is asked about before the arrest is created', async () => {
    mount();
    await chooseArrestee();
    setDateTime('Arrested at', '2026-11-20T10:00');
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'x');
    await userEvent.click(screen.getByRole('button', { name: /^Create the arrest/ }));
    const asked = await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' });
    expect(asked).toHaveTextContent('“Add a charge”');
    expect(posted).toHaveLength(0);
    await userEvent.click(screen.getByRole('button', { name: 'Create without it' }));
    await waitFor(() => expect(posted).toHaveLength(1));
  });
});
