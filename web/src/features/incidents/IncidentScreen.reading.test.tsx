// The reading layout of an incident (roadmap 4.13, D4): a report that is not being edited reads like a report, in
// another order than its form, and nothing typed is lost when the layout changes. The parts that hold forms of their own
// are stood in for by inputs that keep their text only while they are not mounted anew, so the test is about the screen's
// wiring: each part has one parent and one key in both layouts. What a row or a folded form does with its own text is in
// the parts' own tests (PeopleSection, IncidentPropertySection, NarrativesSection, OpeningRow).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { incidentSections } from './incidentSections';

type Mode = 'view' | 'acquiring' | 'editing' | 'lapsed' | 'lost';

const state = vi.hoisted(() => {
  let mode = 'view';
  const listeners = new Set<() => void>();
  return {
    incident: {} as Record<string, unknown>,
    denied: new Set<string>(),
    locationReads: 0,
    readiness: null as object | null,
    lockAnswer: undefined as Promise<void> | undefined,
    lock: {
      get: () => mode,
      set: (next: string) => {
        mode = next;
        listeners.forEach((tell) => tell());
      },
      subscribe: (tell: () => void) => {
        listeners.add(tell);
        return () => listeners.delete(tell);
      },
    },
  };
});

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle', proceed: vi.fn(), reset: vi.fn() }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', displayName: 'Me', permissions: [] }),
  hasPermission: (_user: unknown, permission: string) => !state.denied.has(permission),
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
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  locationQuery: (id: string) => ({
    queryKey: ['locations', 'detail', id],
    queryFn: () => {
      state.locationReads += 1;
      return { id, streetAddress: '2300 E Wrenfield Blvd', city: 'Plano', state: 'TX', postalCode: '75074' };
    },
  }),
}));
vi.mock('../../components/LocationPicker', () => ({
  LocationPicker: () => null,
  locationLine: (l: { streetAddress: string }) => l.streetAddress,
  locationSub: (l: { city: string; postalCode: string }) => `${l.city} ${l.postalCode}`,
}));
vi.mock('../../locks/useRecordLock', async () => {
  const { useSyncExternalStore } = await import('react');
  const calls = {
    noteActivity: vi.fn(),
    // Modify: the lock is taken at once, or once a test's answer comes.
    startEditing: vi.fn(async () => {
      await state.lockAnswer;
      state.lock.set('editing');
      return true;
    }),
    stopEditing: vi.fn(),
    markReleased: vi.fn(),
  };
  return {
    isTransient: () => false,
    useRecordLock: () => ({
      mode: useSyncExternalStore(state.lock.subscribe, state.lock.get),
      takenOver: false,
      ...calls,
    }),
  };
});
vi.mock('../../locks/LockBanner', () => ({
  LockBanner: ({ onModify }: { onModify: () => void }) => (
    <button type="button" onClick={onModify}>
      Modify
    </button>
  ),
}));
vi.mock('../../locks/AmendmentReasonDialog', () => ({ AmendmentReasonDialog: () => null }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentQuery: () => ({ queryKey: ['incident-under-test'], queryFn: () => state.incident }),
  incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
  incidentReadinessQuery: () => ({ queryKey: ['readiness'], queryFn: () => state.readiness, enabled: false }),
}));
vi.mock('./nibrs/api', async (original) => ({
  ...(await original<typeof import('./nibrs/api')>()),
  incidentNibrsQuery: () => ({ queryKey: ['nibrs'], queryFn: () => ({ offenses: [] }), enabled: false }),
}));
// Every part is read and holds something, so none folds: the test is about where the parts stand.
vi.mock('./useIncidentSources', () => {
  const loading = { status: 'loading' };
  return {
    useIncidentSources: () => ({
      header: { charges: loading, persons: loading, nibrs: loading, property: loading, vehicles: loading },
      parts: {
        narratives: loading,
        attachments: loading,
        property: loading,
        digitalEvidence: loading,
        vehicles: loading,
        people: loading,
        arrests: loading,
        citations: loading,
      },
    }),
  };
});
vi.mock('./review/ReviewSlot', () => ({ ReviewSlot: () => <p data-testid="loaded">review</p> }));

/** A part's own form: an input nobody controls, which is empty again if the part is mounted anew. */
const Draft = ({ label }: { label: string }) => <input aria-label={label} />;
const Heading = ({ id, children }: { id: string; children: ReactNode }) => (
  <h2 id={id} tabIndex={-1}>
    {children}
  </h2>
);

vi.mock('./PeopleSection', () => ({
  PeopleSection: ({ rows }: { rows?: boolean }) => (
    <>
      <Draft label="A person half entered" />
      <span data-testid="people-rows">{String(rows)}</span>
    </>
  ),
}));
vi.mock('../property/IncidentPropertySection', () => ({
  IncidentPropertySection: ({ rows }: { rows?: boolean }) => (
    <>
      <Draft label="An item half entered" />
      <span data-testid="property-rows">{String(rows)}</span>
    </>
  ),
}));
vi.mock('../vehicles/IncidentVehiclesSection', () => ({
  IncidentVehiclesSection: ({ rows }: { rows?: boolean }) => (
    <>
      <Draft label="A vehicle half entered" />
      <span data-testid="vehicle-rows">{String(rows)}</span>
    </>
  ),
}));
vi.mock('../../components/NarrativesSection', () => ({
  NarrativesSection: ({ foldAddLabel }: { foldAddLabel?: string }) => (
    <>
      <Draft label="A supplement half written" />
      <span data-testid="narrative-fold">{foldAddLabel ?? 'open'}</span>
    </>
  ),
}));
vi.mock('../../components/AttachmentsSection', () => ({
  AttachmentsSection: () => <Draft label="A file half described" />,
}));
vi.mock('../evidence/HoldsPanel', () => ({
  ReportHolds: () => (
    <section aria-labelledby="sec-evidence-holds">
      <Heading id="sec-evidence-holds">Evidence holds</Heading>
      <Draft label="Why the evidence is held" />
    </section>
  ),
}));
vi.mock('../evidence/DigitalEvidenceCard', () => ({
  DigitalEvidenceCard: () => <Heading id="sec-digital-evidence">Digital evidence</Heading>,
  mayChangeDigitalEvidence: () => false,
}));
vi.mock('./FamilyViolenceSection', () => ({
  FamilyViolenceSection: () => <Heading id="sec-family-violence">Family violence</Heading>,
}));
vi.mock('./nibrs/NibrsSection', () => ({
  NibrsSection: ({ headingId, reading }: { headingId: string; reading: boolean }) => (
    <>
      <Heading id={headingId}>NIBRS</Heading>
      <Draft label="A NIBRS entry half made" />
      <span data-testid="nibrs-line">{String(reading)}</span>
    </>
  ),
}));
vi.mock('./LinkedRecordsSections', () => ({
  IncidentArrestsSection: ({ headingId }: { headingId: string }) => <Heading id={headingId}>Arrests</Heading>,
  IncidentCitationsSection: ({ headingId }: { headingId: string }) => <Heading id={headingId}>Citations</Heading>,
  addLinkedRecord: () => undefined,
}));

for (const [path, name] of [
  ['./review/ReopenRequestSlot', 'ReopenRequestSlot'],
  ['./LifecycleBar', 'LifecycleBar'],
  ['./StateBanners', 'StateBanners'],
  ['./ReadinessPanel', 'ReadinessPanel'],
  ['./DuplicateWarning', 'DuplicateWarning'],
  ['./OffensesSection', 'OffensesSection'],
  ['../cases/IncidentCaseCard', 'IncidentCaseCard'],
  ['../calls/DispatchCard', 'DispatchCard'],
  ['../../components/RestrictionsPanel', 'RestrictionsPanel'],
  ['../../components/DownloadButtons', 'PrintReportButton'],
] as const) {
  vi.doMock(path, async (original) => ({ ...(await original<object>()), [name]: () => null }));
}

const { IncidentScreen } = await import('./IncidentScreen');

const incident = (over: Record<string, unknown> = {}) => ({
  id: '11111111-1111-4111-8111-111111111111',
  recordNumber: 41,
  status: 'Open',
  reviewStatus: 'NotRequired',
  isDeleted: false,
  isVoided: false,
  isLocked: false,
  version: 1,
  createdAtUtc: '2026-12-01T10:00:00Z',
  updatedAtUtc: '2026-12-01T10:00:00Z',
  occurredOn: '2026-12-01T08:30:00Z',
  reportedOn: '2026-12-01T09:00:00Z',
  locationId: 'loc-1',
  officers: [],
  details: {
    incidentNum: '26-004101',
    description: 'Rear door forced overnight.',
    cfsNum: 'CFS-26-018834',
    localNum: '',
  },
  descriptionWithheld: false,
  descriptionWithPseudonym: null,
  ...over,
});

const setLock = (mode: Mode) => act(() => state.lock.set(mode));

async function mount({ startEditing = false } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" startEditing={startEditing} />
    </QueryClientProvider>,
  );
  await screen.findByTestId('loaded');
}

const sectionIds = new Set(incidentSections.map((s) => s.id));
/** The sections' headings on the page, in the page's order. */
const headingsOnPage = () =>
  [...document.querySelectorAll('h2[id], h3[id]')].map((h) => h.id).filter((id) => sectionIds.has(id));

const drafts = [
  'A person half entered',
  'An item half entered',
  'A vehicle half entered',
  'A supplement half written',
  'A file half described',
  'Why the evidence is held',
  'A NIBRS entry half made',
];

beforeEach(() => {
  state.lock.set('view');
  state.incident = incident();
  state.denied.clear();
  state.locationReads = 0;
  state.readiness = null;
  state.lockAnswer = undefined;
});

describe('an incident laid out for reading (roadmap 4.13, D4)', () => {
  it('reads in the report’s order: what happened, who and what, then the record in the side column', async () => {
    await mount();
    expect(headingsOnPage()).toEqual([
      'sec-narratives',
      'sec-desc',
      'sec-people',
      'sec-property',
      'sec-vehicles',
      'sec-offenses',
      'sec-arrests',
      'sec-citations',
      'sec-attachments',
      'sec-digital-evidence',
      'sec-family-violence',
      'sec-nibrs',
      'sec-when',
      'facts-title',
      'sec-numbers',
      'sec-officers',
      'sec-evidence-holds',
    ]);
    // The people, the property and the vehicles are short rows, the state report is one line (D5), and an empty
    // supplement form waits behind its button.
    for (const part of ['people-rows', 'property-rows', 'vehicle-rows', 'nibrs-line'])
      expect(screen.getByTestId(part)).toHaveTextContent('true');
  });

  it('is edited in the form’s order, with the evidence holds still in the side column', async () => {
    await mount();
    await setLock('editing');
    expect(headingsOnPage()).toEqual([
      'sec-numbers',
      'sec-when',
      'sec-officers',
      'sec-offenses',
      'sec-desc',
      'sec-narratives',
      'sec-attachments',
      'sec-property',
      'sec-digital-evidence',
      'sec-vehicles',
      'sec-people',
      'sec-family-violence',
      'sec-arrests',
      'sec-citations',
      'sec-nibrs',
      'facts-title',
      'sec-evidence-holds',
    ]);
    for (const part of ['people-rows', 'property-rows', 'vehicle-rows', 'nibrs-line'])
      expect(screen.getByTestId(part)).toHaveTextContent('false');
  });

  it('has every section’s heading on the page in both layouts, each once', async () => {
    await mount();
    const reading = headingsOnPage();
    expect(new Set(reading).size).toBe(reading.length);
    // The readiness links and the error summary end at an id that is there while the report is read.
    await screen.findByText(/2300 E Wrenfield Blvd/);
    expect(document.getElementById('incident-location')).toHaveTextContent('2300 E Wrenfield Blvd');
    await setLock('editing');
    const editing = headingsOnPage();
    expect(new Set(editing).size).toBe(editing.length);
    expect([...editing].sort()).toEqual([...reading].sort());
  });

  it('draws the report as text while it is read: no field of its form is on the page', async () => {
    await mount();
    expect(screen.getByText('Rear door forced overnight.')).toBeInTheDocument();
    expect(screen.getByText('26-004101', { selector: 'dd' })).toBeInTheDocument();
    expect(screen.getByText('CFS-26-018834')).toBeInTheDocument();
    // A number that was never given takes no line.
    expect(screen.queryByText('Local number')).not.toBeInTheDocument();
    // Each time with its zone, which the header leaves out.
    const when = within(screen.getByRole('region', { name: 'When and where' }));
    expect(when.getByText('Dec 1, 2026, 02:30 CST')).toBeInTheDocument();
    expect(when.getByText('Dec 1, 2026, 03:00 CST')).toBeInTheDocument();
    expect(when.queryByText('Occurred to')).not.toBeInTheDocument();
    for (const name of [/^Description/, /^CFS number/, /^Incident number/, /^Local number/])
      expect(screen.queryByRole('textbox', { name })).not.toBeInTheDocument();
    expect(document.getElementById('incident')).toBeNull();
  });

  it('keeps what is typed in every part through Modify, Save or Release, and a lapsed lock', async () => {
    const user = userEvent.setup();
    await mount();
    for (const name of drafts) await user.type(screen.getByRole('textbox', { name }), `${name}: typed`);
    const typed = () => {
      for (const name of drafts) expect(screen.getByRole('textbox', { name })).toHaveValue(`${name}: typed`);
    };

    // Modify: the lock is being taken, then held.
    await setLock('acquiring');
    typed();
    await setLock('editing');
    typed();
    expect(screen.getByRole('textbox', { name: /^CFS number/ })).toBeInTheDocument();
    // Save or Release: the report is read again.
    await setLock('view');
    typed();
    expect(screen.queryByRole('textbox', { name: /^CFS number/ })).not.toBeInTheDocument();
    // Modify again, and the lock lapses, or is taken over.
    await setLock('editing');
    await setLock('lapsed');
    typed();
    await setLock('lost');
    typed();
  });

  it('keeps the form and its typed values on screen after a lapsed or lost lock, also while Modify takes it again', async () => {
    const user = userEvent.setup();
    await mount();
    await setLock('editing');
    const cfs = screen.getByRole('textbox', { name: /^CFS number/ });
    await user.clear(cfs);
    await user.type(cfs, 'CFS-TYPED');
    const kept = () => expect(screen.getByRole('textbox', { name: /^CFS number/ })).toHaveValue('CFS-TYPED');

    await setLock('lapsed');
    kept();
    // Modify after the lapse: the lock's mode is `acquiring`, where the report is neither edited nor "unsaved".
    await setLock('acquiring');
    kept();
    await setLock('editing');
    kept();
    await setLock('lost');
    kept();
    // The rest of the page keeps the editing layout with it, the state report in full too.
    expect(screen.getByTestId('nibrs-line')).toHaveTextContent('false');
    // The form is on the page once: the side column does not say the numbers beside it.
    expect(screen.queryByText('CFS-26-018834')).not.toBeInTheDocument();
    expect(screen.getAllByRole('heading', { name: 'Report numbers' })).toHaveLength(1);
  });

  it('puts the focus in the form’s first field after Modify, where the form was not on the page', async () => {
    const user = userEvent.setup();
    await mount();
    await user.click(screen.getByRole('button', { name: 'Modify' }));
    // The incident number is read-only: the first field that takes input is the next one.
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^CFS number/ })).toHaveFocus());
  });

  it('leaves the focus with somebody who goes on typing while Modify waits for the lock', async () => {
    const user = userEvent.setup();
    await mount();
    let take = () => {};
    state.lockAnswer = new Promise((resolve) => (take = resolve));
    await user.click(screen.getByRole('button', { name: 'Modify' }));
    const supplement = screen.getByRole('textbox', { name: 'A supplement half written' });
    await user.type(supplement, 'The caller ');
    await act(async () => {
      take();
      await state.lockAnswer;
    });
    const cfs = await screen.findByRole('textbox', { name: /^CFS number/ });
    await act(() => new Promise((done) => setTimeout(done, 100)));
    await user.keyboard('said he saw');
    expect(supplement).toHaveValue('The caller said he saw');
    expect(cfs).toHaveValue('CFS-26-018834');
  });

  it('leaves the focus with somebody who goes on typing while an Add waits for the lock', async () => {
    const user = userEvent.setup();
    state.incident = incident({ details: { incidentNum: '26-004101', description: '', cfsNum: '', localNum: '' } });
    state.readiness = { isComplete: true, missing: [], missingText: '' };
    await mount();
    let take = () => {};
    state.lockAnswer = new Promise((resolve) => (take = resolve));
    const notOnReport = await screen.findByRole('region', { name: 'Not on this report' });
    await user.click(within(notOnReport).getByRole('button', { name: /description/i }));
    const supplement = screen.getByRole('textbox', { name: 'A supplement half written' });
    await user.type(supplement, 'The caller ');
    await act(async () => {
      take();
      await state.lockAnswer;
    });
    const description = await screen.findByRole('textbox', { name: /^Description/ });
    await act(() => new Promise((done) => setTimeout(done, 100)));
    await user.keyboard('said he saw');
    expect(supplement).toHaveValue('The caller said he saw');
    expect(description).toHaveValue('');
  });

  it('keeps the focus on the page’s heading for an arrival that starts editing', async () => {
    await mount({ startEditing: true });
    const heading = screen.getByRole('heading', { level: 1 });
    act(() => heading.focus());
    await screen.findByRole('textbox', { name: /^CFS number/ });
    await act(() => new Promise((done) => setTimeout(done, 100)));
    expect(heading).toHaveFocus();
  });

  it.each([
    ['Save or Release', 'view', /^Description/, 'sec-desc'],
    ['Save or Release', 'view', /^CFS number/, 'sec-numbers'],
    ['a lapsed lock', 'lapsed', /^Description/, 'sec-desc'],
  ] as const)(
    'takes the focus, after %s (%s), from a field of the form to where the report says that part',
    async (_, mode, name, headingId) => {
      await mount();
      await setLock('editing');
      act(() => screen.getByRole('textbox', { name }).focus());
      await setLock(mode);
      await waitFor(() => expect(document.getElementById(headingId)).toHaveFocus());
    },
  );

  it('leaves the focus in another part when the form leaves the page', async () => {
    await mount();
    await setLock('editing');
    const person = screen.getByRole('textbox', { name: 'A person half entered' });
    act(() => person.focus());
    await setLock('view');
    await act(() => new Promise((done) => setTimeout(done, 100)));
    expect(person).toHaveFocus();
  });

  it('leaves the focus where it is when Modify takes the lock again over a form that stayed', async () => {
    const user = userEvent.setup();
    await mount();
    await setLock('editing');
    const cfs = screen.getByRole('textbox', { name: /^CFS number/ });
    await user.type(cfs, '-X');
    await setLock('lapsed');
    const modify = screen.getByRole('button', { name: 'Modify' });
    await user.click(modify);
    // Longer than the second the focus is looked for.
    await act(() => new Promise((done) => setTimeout(done, 100)));
    expect(document.activeElement).toBe(modify);
  });

  it('reads like a report again after a lapsed lock with nothing typed', async () => {
    await mount();
    await setLock('editing');
    await setLock('lapsed');
    expect(screen.queryByRole('textbox', { name: /^CFS number/ })).not.toBeInTheDocument();
    expect(screen.getByText('CFS-26-018834')).toBeInTheDocument();
  });

  it('withholds from a role what it cannot read, and never says "none" for it', async () => {
    state.denied = new Set(['property.read', 'location.read', 'vehicle.read']);
    await mount();
    expect(screen.queryByRole('heading', { name: 'Property' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Vehicles' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'An item half entered' })).not.toBeInTheDocument();
    expect(document.getElementById('incident-location')).toHaveTextContent(
      'A location is recorded; your role cannot read locations.',
    );
    expect(state.locationReads).toBe(0);
  });

  it('says a description shown with a victim’s details replaced is kept as recorded, and offers no change', async () => {
    state.incident = incident({
      descriptionWithheld: true,
      details: { incidentNum: '26-004101', description: '[A.B.] called.', cfsNum: '', localNum: '' },
    });
    await mount();
    expect(screen.getByText('[A.B.] called.')).toBeInTheDocument();
    expect(screen.getByText(/Only a user who may see the victim’s name can change it/)).toBeInTheDocument();
  });

  it('asks for the place once, though the header and the side column both say it', async () => {
    await mount();
    await screen.findByText(/2300 E Wrenfield Blvd/);
    expect(state.locationReads).toBe(1);
  });

  it('reads a deleted report the same way, without the parts it leaves out today', async () => {
    state.incident = incident({ isDeleted: true });
    await mount();
    const headings = headingsOnPage();
    expect(headings.slice(0, 2)).toEqual(['sec-narratives', 'sec-desc']);
    for (const gone of ['sec-people', 'sec-nibrs', 'sec-evidence-holds', 'sec-family-violence'])
      expect(headings).not.toContain(gone);
    expect(screen.getByText('Rear door forced overnight.')).toBeInTheDocument();
  });
});
