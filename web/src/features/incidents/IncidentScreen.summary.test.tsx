// The incident's header and its folded parts on the screen (roadmap 4.13 PR 1): no protected name in the header, what
// folds and what opens it, and where the focus goes. The parts themselves are stood in for, as in
// IncidentScreen.pseudonym.test.tsx; their reads are not, since the header and the folding are made of them.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { goToSection } from '../../layout/screenSections';
import { recentForm, recentRecord } from '../../test/recentFields';

const state = vi.hoisted(() => ({
  mode: 'view' as 'view' | 'editing',
  denied: [] as string[],
  startEditing: vi.fn(),
  answers: {} as Record<string, unknown>,
  asked: new Set<string>(),
}));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, id }: { children: ReactNode; id?: string }) => (
    <a id={id} href="/app/x">
      {children}
    </a>
  ),
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle', proceed: vi.fn(), reset: vi.fn() }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: (_: unknown, permission: string) => !state.denied.includes(permission),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      lockTimeoutSeconds: 600,
      ambiguousLocalTime: 'ask',
    },
    error: null,
  }),
}));
vi.mock('../../locks/useRecordLock', () => ({
  isTransient: () => false,
  useRecordLock: () => ({
    mode: state.mode,
    takenOver: false,
    noteActivity: vi.fn(),
    startEditing: state.startEditing,
    stopEditing: vi.fn(),
    markReleased: vi.fn(),
  }),
}));
vi.mock('../../locks/LockBanner', () => ({ LockBanner: () => <p>The lock notice</p> }));
vi.mock('../pins/PinButton', () => ({ PinButton: () => null }));

/** A read by its name in `state.answers`: an Error fails, and `undefined` never answers. */
const answer = vi.hoisted(() => (name: string) => () => ({
  queryKey: ['test', name],
  queryFn: () => {
    state.asked.add(name);
    const data = state.answers[name];
    if (data === undefined) return new Promise(() => {});
    return data instanceof Error ? Promise.reject(data) : Promise.resolve(data);
  },
  retry: false,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentQuery: answer('incident'),
  incidentReviewQuery: answer('review'),
  incidentReadinessQuery: answer('readiness'),
  incidentChargesQuery: answer('charges'),
  incidentArrestsQuery: answer('arrests'),
  incidentCitationsQuery: answer('citations'),
  narrativesQuery: answer('narratives'),
}));
vi.mock('./people', async (original) => ({
  ...(await original<typeof import('./people')>()),
  incidentPersonsQuery: answer('persons'),
}));
vi.mock('./nibrs/api', async (original) => ({
  ...(await original<typeof import('./nibrs/api')>()),
  incidentNibrsQuery: answer('nibrs'),
}));
vi.mock('../property/api', async (original) => ({
  ...(await original<typeof import('../property/api')>()),
  incidentPropertyQuery: answer('property'),
}));
vi.mock('../vehicles/api', async (original) => ({
  ...(await original<typeof import('../vehicles/api')>()),
  incidentVehiclesQuery: answer('vehicles'),
}));
vi.mock('../../api/attachments', async (original) => ({
  ...(await original<typeof import('../../api/attachments')>()),
  attachmentsQuery: answer('attachments'),
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  locationQuery: answer('location'),
}));
const part = vi.hoisted(() => (name: string) => ({
  [name]: ({ startAdding, startWith }: { startAdding?: boolean; startWith?: { identifier: string } }) => (
    <button type="button">{`${name}${startAdding ? ', adding' : ''}${startWith ? ` ${startWith.identifier}` : ''}`}</button>
  ),
}));
vi.mock('../evidence/DigitalEvidenceCard', async (original) => ({
  ...(await original<typeof import('../evidence/DigitalEvidenceCard')>()),
  digitalEvidenceQuery: answer('digitalEvidence'),
}));
vi.mock('./PeopleSection', () => part('PeopleSection'));
vi.mock('../property/IncidentPropertySection', () => part('IncidentPropertySection'));
vi.mock('../vehicles/IncidentVehiclesSection', () => part('IncidentVehiclesSection'));
vi.mock('../../components/AttachmentsSection', () => part('AttachmentsSection'));
vi.mock('../../components/LocationPicker', () => part('LocationPicker'));
vi.mock('./review/ReviewSlot', () => ({
  ReviewSlot: ({ onUse }: { onUse?: () => void }) => (
    <section aria-label="The review">
      <button type="button" onClick={onUse}>
        Approve
      </button>
    </section>
  ),
}));
vi.mock('../../components/NarrativesSection', () => ({
  NarrativesSection: () => <input id="new-narrative-title" aria-label="Title" />,
}));

for (const [path, name] of [
  ['../../components/RestrictionsPanel', 'RestrictionsPanel'],
  ['./review/ReopenRequestSlot', 'ReopenRequestSlot'],
  ['./nibrs/NibrsSection', 'NibrsSection'],
  ['./LifecycleBar', 'LifecycleBar'],
  ['./DuplicateWarning', 'DuplicateWarning'],
  ['./FamilyViolenceSection', 'FamilyViolenceSection'],
  ['../evidence/HoldsPanel', 'ReportHolds'],
  ['../cases/IncidentCaseCard', 'IncidentCaseCard'],
  ['../calls/DispatchCard', 'DispatchCard'],
] as const) {
  vi.doMock(path, async (original) => ({ ...(await original<object>()), [name]: () => null }));
}

const { IncidentScreen } = await import('./IncidentScreen');
const { incidentKeys } = await import('./api');

const id = '11111111-1111-4111-8111-111111111111';
const incident = (over: object = {}) => ({
  id,
  recordNumber: 41,
  status: 'Open',
  reviewStatus: 'NotRequired',
  isDeleted: false,
  isVoided: false,
  isLocked: false,
  version: '1',
  createdAtUtc: '2026-12-01T10:00:00Z',
  updatedAtUtc: '2026-12-01T10:00:00Z',
  locationId: null,
  occurredOn: '2026-12-18T08:47:00Z',
  officers: [],
  details: { incidentNum: '26-004101', description: '', cfsNum: '', localNum: '' },
  descriptionWithheld: false,
  descriptionWithPseudonym: null,
  ...over,
});
const review = { reviewStatus: 'NotRequired', approvalRequired: false, amendments: [], actions: {} };
const victim = (snapshot: object | null, over: object = {}) => ({
  involvementId: 'inv-1',
  nameId: 'n-1',
  roleValue: 'Victim',
  roleLabel: 'Victim',
  sequenceNumber: 1,
  nameWithheld: false,
  pseudonym: null,
  snapshot,
  ...over,
});

beforeEach(() => {
  state.mode = 'view';
  state.denied = [];
  state.asked.clear();
  state.startEditing.mockReset().mockResolvedValue(false);
  state.answers = {
    incident: incident(),
    review,
    readiness: { isComplete: true, missing: [], missingText: '' },
    charges: [{ chargeId: 'c', offenseName: 'ROBBERY', offenseLevel: 2, levelLabel: 'Second degree felony' }],
    arrests: [],
    citations: [],
    narratives: [],
    persons: { people: [], arrestees: [] },
    nibrs: { victims: [], offenders: [], arrestees: [], offenses: [] },
    property: [],
    vehicles: { vehicles: [], propertyVehicles: [] },
    attachments: { items: [], newFilesWithheld: false },
    digitalEvidence: [],
  };
});
afterEach(() => {
  window.location.hash = '';
});

let client: QueryClient;
let recent: ReturnType<typeof recentForm>;
async function mount() {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  recent = recentForm();
  const screenOf = () => (
    <QueryClientProvider client={client}>{recent.around(<IncidentScreen id={id} />)}</QueryClientProvider>
  );
  const view = render(screenOf());
  const card = await screen.findByRole('region', { name: 'Not on this report' });
  return { ...view, card, again: () => view.rerender(screenOf()) };
}
const header = () => document.querySelector('[data-record-summary]') as HTMLElement;
const heading = (name: string) => screen.queryByRole('heading', { level: 2, name });

describe('the incident’s header', () => {
  it('holds the number and the offense in the page’s heading, with the notices above the four cells', async () => {
    await mount();
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Incident 26-004101 ROBBERY');
    expect(
      within(header())
        .getAllByRole('term')
        .map((t) => t.textContent),
    ).toEqual(['Who', 'What', 'When', 'Where']);
    const notice = screen.getByText('The lock notice');
    expect(notice.compareDocumentPosition(header()) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('shows a protected victim as the server sent them, once, and nothing of the name anywhere in it', async () => {
    const hidden = { nameWithheld: true, pseudonym: 'A.B.', nameRecordNumber: null };
    state.answers['persons'] = {
      people: [victim({ displayName: '[A.B.]', nameType: 'Individual' }, hidden)],
      arrestees: [],
    };
    state.answers['nibrs'] = {
      victims: [{ details: { victimType: 'I', nameId: null }, nameDisplay: 'A.B.' }],
      offenders: [],
      arrestees: [],
      offenses: [],
    };
    // The texts for a user who may see the name, which this one is never sent: the header would not use them anyway.
    state.answers['incident'] = incident({
      details: { incidentNum: '26-004101', description: '[A.B.] called.' },
      descriptionWithheld: true,
      descriptionWithPseudonym: 'Alma Pseudovictim called.',
    });
    await mount();
    await waitFor(() => expect(header()).toHaveTextContent('[A.B.]'));
    expect(header().textContent?.match(/A\.B\./g)).toHaveLength(1);
    const top = screen.getByRole('heading', { level: 1 }).closest('div')?.parentElement?.parentElement;
    expect(top).toContainElement(header());
    expect(top).not.toHaveTextContent('Pseudovictim');
    expect(top).not.toHaveTextContent('called');
  });

  it('asks for nothing the role may not read, says so, and lists none of it as empty', async () => {
    state.denied = ['records.read', 'property.read', 'arrest.read', 'arrest.write', 'charge.read'];
    const { card } = await mount();
    expect(header()).toHaveTextContent('Your role cannot read names');
    for (const read of ['persons', 'narratives', 'attachments', 'digitalEvidence', 'property', 'arrests', 'charges'])
      expect(state.asked).not.toContain(read);
    expect(header()).not.toHaveTextContent(/listed|none/i);
    for (const words of [/person|people/i, /propert/i, /arrest/i, /file|attachment/i, /recording/i])
      expect(card).not.toHaveTextContent(words);
  });
});

describe('the review', () => {
  const approved = { ...review, reviewStatus: 'Approved', approvalRequired: true };
  const place = () =>
    header().compareDocumentPosition(screen.getByRole('region', { name: 'The review' })) &
    Node.DOCUMENT_POSITION_FOLLOWING
      ? 'below'
      : 'above';
  const settled = async () => {
    state.answers['incident'] = incident({ reviewStatus: 'Approved' });
    state.answers['review'] = approved;
    const mounted = await mount();
    await waitFor(() => expect(place()).toBe('below'));
    return mounted;
  };

  it('stands below the four cells once it is an approval with nothing left to do, and above them while editing', async () => {
    const { again } = await settled();
    state.mode = 'editing';
    again();
    expect(place()).toBe('above');
  });

  it('stays below when it is used there, and moves above for an edit all the same', async () => {
    const { again } = await settled();
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));
    expect(place()).toBe('below');
    state.mode = 'editing';
    again();
    expect(place()).toBe('above');
    state.mode = 'view';
    again();
    expect(place()).toBe('below');
  });

  it('keeps its place when a step is taken in it, so what it then says is not lost', async () => {
    state.answers['review'] = { ...approved, reviewStatus: 'Pending', actions: { canApprove: true } };
    await mount();
    await waitFor(() => expect(screen.getByRole('region', { name: 'Not on this report' })).toBeInTheDocument());
    const slot = screen.getByRole('region', { name: 'The review' });
    expect(place()).toBe('above');
    state.answers['review'] = approved;
    await userEvent.click(within(slot).getByRole('button', { name: 'Approve' }));
    await act(() => client.invalidateQueries({ queryKey: ['test', 'review'] }));
    expect(client.getQueryData(['test', 'review'])).toEqual(approved);
    expect(screen.getByRole('region', { name: 'The review' })).toBe(slot);
    expect(place()).toBe('above');
  });
});

describe('the parts that are not on the report', () => {
  it('fold into one card of buttons, and pass axe', async () => {
    const { card, container } = await mount();
    await waitFor(() => expect(within(card).getAllByRole('listitem')).toHaveLength(9));
    for (const name of ['Description', 'Narratives', 'Attachments', 'Property', 'Vehicles', 'People', 'Arrests'])
      expect(heading(name)).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('stay as they are while loading, when they failed and when they hold something', async () => {
    state.answers['persons'] = undefined;
    state.answers['property'] = new Error('no');
    state.answers['vehicles'] = { vehicles: [], propertyVehicles: null };
    await mount();
    for (const name of ['People', 'Property', 'Vehicles']) expect(heading(name)).toBeInTheDocument();
  });

  it('open at their Add form from the button, and stay', async () => {
    const { card } = await mount();
    await userEvent.click(await within(card).findByRole('button', { name: 'Add property' }));
    expect(screen.getByRole('button', { name: 'IncidentPropertySection, adding' })).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: 'Add property' })).not.toBeInTheDocument();
    // Another opened after it leaves it where it is.
    await userEvent.click(within(card).getByRole('button', { name: 'Add person' }));
    expect(heading('Property')).toBeInTheDocument();
  });

  it('take a person or a vehicle from the Recent panel while the report is edited, and open with it (roadmap 5.1)', async () => {
    const { again } = await mount();
    await waitFor(() => expect(heading('People')).toBeNull());
    expect([recent.offers('person'), recent.offers('vehicle')]).toEqual([[], []]);
    state.mode = 'editing';
    again();
    await waitFor(() =>
      expect([recent.offers('person'), recent.offers('vehicle')]).toEqual([['People'], ['Vehicles']]),
    );
    recent.use(recentRecord('Name', 'name-9', 'Carter, Marcus'), 'People');
    expect(await screen.findByRole('button', { name: 'PeopleSection, adding Carter, Marcus' })).toBeInTheDocument();
    // The next part opened by hand has nothing of the record.
    await userEvent.click(screen.getByRole('button', { name: 'Add a vehicle' }));
    expect(await screen.findByRole('button', { name: 'IncidentVehiclesSection, adding' })).toBeInTheDocument();
  });

  it('take a place on the closed "When and where", which opens with it, and by hand opens without it (roadmap 4.13, D6)', async () => {
    state.answers.incident = incident({ locationId: 'loc-1' });
    const { again } = await mount();
    expect(recent.offers('place')).toEqual([]);
    state.mode = 'editing';
    again();
    await waitFor(() => expect(recent.offers('place')).toEqual(['Location']));
    expect(screen.queryByRole('button', { name: /^LocationPicker/ })).toBeNull();
    recent.use(recentRecord('Location', 'loc-9', '100 Main St'), 'Location');
    expect(await screen.findByRole('button', { name: 'LocationPicker 100 Main St' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Close When and where' }));
    await userEvent.click(screen.getByRole('button', { name: 'Change When and where' }));
    expect(screen.getByRole('button', { name: 'LocationPicker' })).toBeInTheDocument();
  });

  it('take none from the Recent panel from a user who may not add them', async () => {
    state.denied = ['records.write'];
    state.mode = 'editing';
    await mount();
    expect([recent.offers('person'), recent.offers('vehicle')]).toEqual([[], []]);
  });

  it('open without an Add form when gone to from the Sections menu, which then has the heading to focus', async () => {
    await mount();
    act(() => goToSection('sec-vehicles'));
    await waitFor(() => expect(heading('Vehicles')).toHaveFocus());
    expect(screen.getByRole('button', { name: 'IncidentVehiclesSection' })).toBeInTheDocument();
  });

  it('are open when the address names them', async () => {
    window.location.hash = '#sec-people';
    await mount();
    expect(heading('People')).toBeInTheDocument();
  });

  it('take Modify first where adding needs it, then show the form with the focus in it', async () => {
    const { card, again } = await mount();
    state.startEditing.mockImplementation(async () => {
      state.mode = 'editing';
      return true;
    });
    await userEvent.click(await within(card).findByRole('button', { name: 'Add a narrative' }));
    await waitFor(() => expect(state.startEditing).toHaveBeenCalledOnce());
    again();
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Title' })).toHaveFocus());
    expect(heading('Narratives')).toBeInTheDocument();
  });

  it('stay folded when Modify was refused, and do not open at a later Modify', async () => {
    const { card, again } = await mount();
    await userEvent.click(await within(card).findByRole('button', { name: 'Add a narrative' }));
    await waitFor(() => expect(state.startEditing).toHaveBeenCalledOnce());
    state.mode = 'editing';
    again();
    // Two frames is what opening after Modify waits for.
    await act(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(() => r(undefined)))));
    expect(heading('Narratives')).toBeNull();
  });

  describe('on an approved report', () => {
    beforeEach(() => {
      state.answers['incident'] = incident({ reviewStatus: 'Approved' });
      state.answers['review'] = { ...review, reviewStatus: 'Approved', actions: { modifyNeedsAmendment: true } };
      state.startEditing.mockImplementation(async () => {
        state.mode = 'editing';
        return true;
      });
    });
    const askedWhy = async (card: HTMLElement) => {
      await userEvent.click(await within(card).findByRole('button', { name: 'Add person' }));
      const dialog = await screen.findByRole('dialog');
      expect(state.startEditing).not.toHaveBeenCalled();
      return dialog;
    };

    it('ask why first, then show the form', async () => {
      const { card, again } = await mount();
      const dialog = await askedWhy(card);
      await userEvent.type(within(dialog).getByRole('textbox'), 'A witness called back.');
      await userEvent.click(within(dialog).getAllByRole('button').at(-1) as HTMLElement);
      await waitFor(() => expect(state.startEditing).toHaveBeenCalledOnce());
      again();
      expect(await screen.findByRole('button', { name: 'PeopleSection, adding' })).toBeInTheDocument();
    });

    it('open nothing at a later Modify when the question was cancelled', async () => {
      const { card, again } = await mount();
      const dialog = await askedWhy(card);
      await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
      state.mode = 'editing';
      again();
      await act(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(() => r(undefined)))));
      expect(heading('People')).toBeNull();
    });
  });

  it('offer a supplement beside the report’s narrative, which needs no Modify', async () => {
    state.answers['review'] = { ...review, actions: { canWriteSupplement: true } };
    const { card } = await mount();
    await userEvent.click(await within(card).findByRole('button', { name: 'Write a supplement' }));
    expect(state.startEditing).not.toHaveBeenCalled();
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Title' })).toHaveFocus());
  });

  it('are plain words to a user who may not add them', async () => {
    state.denied = ['records.write', 'incident.write', 'arrest.write', 'citation.write'];
    const { card } = await mount();
    await waitFor(() => expect(within(card).getAllByRole('listitem')).toHaveLength(9));
    expect(within(card).queryByRole('button')).toBeNull();
    expect(within(card).queryByRole('link')).toBeNull();
    expect(card).toHaveTextContent('NarrativesAttachments');
  });

  it('do not fold what the agency requires: one line in its place, and open while editing', async () => {
    state.answers['readiness'] = { isComplete: false, missing: ['Narrative'], missingText: '' };
    const { card, again } = await mount();
    const line = await screen.findByRole('region', { name: 'Narratives' });
    await waitFor(() =>
      expect(line.isConnected && within(line).getByRole('button', { name: 'Add a narrative' })).toBeTruthy(),
    );
    expect(within(card).queryByText(/narrative/i)).toBeNull();
    state.mode = 'editing';
    again();
    expect(screen.getByRole('textbox', { name: 'Title' })).toBeInTheDocument();
  });

  it('take the readiness link to the line of a required description, which has no field while viewing', async () => {
    state.answers['incident'] = incident({ status: 'Draft' });
    state.answers['readiness'] = { isComplete: false, missing: ['Description'], missingText: 'a description' };
    await mount();
    await userEvent.click(await screen.findByRole('link', { name: /description/i }));
    expect(heading('Description')).toHaveFocus();
  });

  it('leave a deleted report as it was', async () => {
    client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    state.answers['incident'] = incident({ isDeleted: true });
    // Under the screen's own key, which is what the parts look at before they ask.
    client.setQueryData(incidentKeys.detail(id), state.answers['incident']);
    render(
      <QueryClientProvider client={client}>
        <IncidentScreen id={id} />
      </QueryClientProvider>,
    );
    expect(await screen.findByRole('heading', { level: 2, name: 'Narratives' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Not on this report' })).toBeNull();
    expect(header()).not.toHaveTextContent('Who');
    for (const read of ['persons', 'nibrs', 'narratives', 'attachments', 'digitalEvidence', 'arrests', 'citations'])
      expect(state.asked).not.toContain(read);
  });
});
