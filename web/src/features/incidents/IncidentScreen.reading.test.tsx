// How an incident is laid out (roadmap 4.13, D4 and D6): it reads like a report, Modify leaves everything where it is and
// each part of its one form opens in place, and nothing typed is lost on the way. The parts that hold forms of their own
// are stood in for by inputs that keep their text only while they are not mounted anew, so the test is about the screen's
// wiring. What a row or a folded form does with its own text is in the parts' own tests (PeopleSection,
// IncidentPropertySection, NarrativesSection, OpeningRow), and what a part of the form does in FormPart.test.tsx.
import { useState, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { useReportTyping } from '../../components/useReportTyping';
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

const saveIncident = vi.fn();

/** A picker's search box: what is typed in it is its own until something is chosen. */
function SearchBox({ label, onTyping }: { label: string; onTyping: (typing: boolean) => void }) {
  const [text, setText] = useState('');
  useReportTyping(text, onTyping);
  return <input aria-label={label} value={text} onChange={(e) => setText(e.currentTarget.value)} />;
}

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
  LocationPicker: ({ onTyping }: { onTyping: (typing: boolean) => void }) => (
    <SearchBox label="Search for a place" onTyping={onTyping} />
  ),
  locationLine: (l: { streetAddress: string }) => l.streetAddress,
  locationSub: (l: { city: string; postalCode: string }) => `${l.city} ${l.postalCode}`,
}));
vi.mock('./OffensesSection', () => ({
  OffensesSection: ({ isEditing, onTyping }: { isEditing: boolean; onTyping: (typing: boolean) => void }) =>
    isEditing && <SearchBox label="Search for a charge" onTyping={onTyping} />,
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
  LockBanner: ({
    lock,
    onModify,
    onRelease,
    saveBlocked,
    editingActions,
  }: {
    lock: { mode: string };
    onModify: () => void;
    onRelease: () => void;
    saveBlocked?: string;
    editingActions?: ReactNode;
  }) =>
    lock.mode === 'editing' ? (
      <div data-editing-bar="">
        <button type="button" onClick={onRelease}>
          Release
        </button>
        {editingActions}
        <button type="submit" form="incident">
          Save
        </button>
        <p data-testid="save-blocked">{saveBlocked}</p>
      </div>
    ) : (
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
  saveIncident: (...args: unknown[]) => saveIncident(...args),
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
  PeopleSection: () => <Draft label="A person half entered" />,
}));
vi.mock('../property/IncidentPropertySection', () => ({
  IncidentPropertySection: () => <Draft label="An item half entered" />,
}));
vi.mock('../vehicles/IncidentVehiclesSection', () => ({
  IncidentVehiclesSection: () => <Draft label="A vehicle half entered" />,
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
  NibrsSection: ({ headingId, onDraft }: { headingId: string; onDraft: (draft: boolean) => void }) => (
    <>
      <Heading id={headingId}>NIBRS</Heading>
      <Draft label="A NIBRS entry half made" />
      <button type="button" onClick={() => onDraft(true)}>
        Pick a drug type
      </button>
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
  saveIncident.mockReset().mockResolvedValue(undefined);
});

// The screen watches the focus for about a second after a button goes (focusAfterDialog.ts): one test's watch must not
// move the focus of the next.
const frame = window.requestAnimationFrame;
beforeEach(() => {
  let over = false;
  const frames = vi
    .spyOn(window, 'requestAnimationFrame')
    .mockImplementation((run) => frame((at) => (over ? undefined : run(at))));
  return () => {
    over = true;
    frames.mockRestore();
  };
});

const field = (name: RegExp) => screen.queryByRole('textbox', { name });
const partButton = (name: string) => screen.queryByRole('button', { name });
const press = (name: string) => userEvent.click(screen.getByRole('button', { name }));
const later = () => act(() => new Promise((done) => setTimeout(done, 100)));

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
  });

  it('is edited where it is read: Modify moves nothing, draws no field, and gives each part its one button', async () => {
    await mount();
    const reading = headingsOnPage();
    expect(screen.queryByRole('button', { name: /^Change / })).not.toBeInTheDocument();
    await setLock('editing');
    expect(headingsOnPage()).toEqual(reading);
    expect(screen.getAllByRole('button', { name: /^Change / }).map((b) => b.getAttribute('aria-label'))).toEqual([
      'Change Description',
      'Change Offenses',
      'Change When and where',
      'Change Report numbers',
      'Change Officers',
    ]);
    expect(screen.getByText('Rear door forced overnight.')).toBeInTheDocument();
    for (const name of [/^Description/, /^CFS number/, /^Local number/]) expect(field(name)).not.toBeInTheDocument();
  });

  it('opens a part where a value in it is clicked, at that value’s field', async () => {
    const user = userEvent.setup();
    state.incident = incident({ officers: [{ userId: 'o1', role: 'Assisting', name: 'Dana Whitfield' }] });
    await mount();
    await user.click(screen.getByRole('button', { name: 'Modify' }));
    const region = (name: string) => within(screen.getByRole('region', { name }));

    await user.click(region('Report numbers').getByText('CFS-26-018834'));
    // A mouse’s click opens after the wait for a second one.
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'CFS number' })).toHaveFocus());
    // A recorded time goes to its time, ready to be typed over.
    await user.click(region('When and where').getByText('Occurred from'));
    const time = await screen.findByRole('textbox', { name: 'Occurred from, time' });
    await waitFor(() => expect(time).toHaveFocus());
    expect((time as HTMLInputElement).selectionEnd).toBe('02:30'.length);
    await user.click(region('Officers').getByText(/Dana Whitfield/));
    await waitFor(() =>
      expect(region('Officers').getByRole('button', { name: /Add an assisting officer/ })).toHaveFocus(),
    );
  });

  it('opens every part with "Open all", an empty description too, also at the next Modify, until "Close all"', async () => {
    const user = userEvent.setup();
    state.incident = incident({ details: { incidentNum: '26-004101', description: '', cfsNum: '1', localNum: '' } });
    await mount();
    await user.click(screen.getByRole('button', { name: 'Modify' }));
    expect(screen.queryByRole('textbox', { name: 'Description' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Open all' }));
    for (const name of ['Description', 'Report numbers', 'When and where', 'Officers'])
      expect(screen.getByRole('button', { name: `Close ${name}` })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Release' }));
    setLock('view');
    await user.click(screen.getByRole('button', { name: 'Modify' }));
    expect(screen.getByRole('textbox', { name: 'Description' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Close all' }));
    expect(screen.queryByRole('button', { name: /^Close / })).not.toBeInTheDocument();
    expect(window.localStorage.getItem('ar.openParts.me')).toBe('');
  });

  it('leaves a withheld description closed under "Open all"', async () => {
    const user = userEvent.setup();
    window.localStorage.setItem('ar.openParts.me', 'all');
    state.incident = incident({ descriptionWithheld: true });
    await mount();
    await user.click(screen.getByRole('button', { name: 'Modify' }));
    expect(screen.getByRole('button', { name: 'Close Report numbers' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Description' })).not.toBeInTheDocument();
    window.localStorage.clear();
  });

  it('opens one part to its fields in its place, and closes it again', async () => {
    await mount();
    await setLock('editing');
    const order = headingsOnPage();
    await press('Change Report numbers');
    await waitFor(() => expect(field(/^CFS number/)).toHaveFocus());
    expect(headingsOnPage()).toEqual(order);
    expect(field(/^Description/)).not.toBeInTheDocument();
    // Said once: the text gave way to the fields.
    expect(screen.queryByText('CFS-26-018834')).not.toBeInTheDocument();
    await press('Close Report numbers');
    expect(field(/^CFS number/)).not.toBeInTheDocument();
    expect(screen.getByText('CFS-26-018834')).toBeInTheDocument();
    await waitFor(() => expect(partButton('Change Report numbers')).toHaveFocus());
  });

  it('opens by itself what a new draft lacks, and what the agency requires and is missing', async () => {
    state.incident = incident({
      status: 'Draft',
      locationId: null,
      details: { incidentNum: '26-004101', description: '', cfsNum: '', localNum: '' },
    });
    state.readiness = { isComplete: false, missing: ['Description'], missingText: 'a description' };
    await mount();
    await screen.findByRole('button', { name: 'Add a description' });
    await setLock('editing');
    for (const name of ['Close Report numbers', 'Close When and where', 'Close Description', 'Change Officers'])
      expect(partButton(name)).toBeInTheDocument();
    // Closed by the officer, it stays closed.
    await press('Close Report numbers');
    await press('Change Officers');
    expect(partButton('Change Report numbers')).toBeInTheDocument();
  });

  it('sends what was typed in a part though another was opened since, and says what is not saved', async () => {
    const user = userEvent.setup();
    await mount();
    await setLock('editing');
    await press('Change Report numbers');
    await user.type(await screen.findByRole('textbox', { name: /^Local number/ }), 'L-77');
    // Not saved: in view, and with no button that would hide it.
    const numbers = within(screen.getByRole('region', { name: 'Report numbers' }));
    expect(numbers.getByText('Not saved')).toBeInTheDocument();
    expect(partButton('Close Report numbers')).not.toBeInTheDocument();
    await press('Change Description');
    await user.type(await screen.findByRole('textbox', { name: /^Description/ }), ' No one hurt.');
    expect(field(/^Local number/)).toHaveValue('L-77');
    await press('Save');
    await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
    expect(saveIncident.mock.calls[0]?.[1]).toMatchObject({
      localNum: 'L-77',
      description: 'Rear door forced overnight. No one hurt.',
      cfsNum: 'CFS-26-018834',
      expectedVersion: 1,
    });
  });

  it.each([
    ['a place', 'When and where', 'Search for a place'],
    ['a charge', 'Offenses', 'Search for a charge'],
  ])('offers no Close that would drop a search typed for %s, and closes with the edit', async (_, title, box) => {
    const user = userEvent.setup();
    await mount();
    await setLock('editing');
    await press(`Change ${title}`);
    const search = await screen.findByRole('textbox', { name: box });
    await user.type(search, '900 Elm');
    expect(partButton(`Close ${title}`)).not.toBeInTheDocument();
    await user.clear(search);
    expect(partButton(`Close ${title}`)).toBeInTheDocument();
    await user.type(search, '900 Elm');
    // A search is nothing to save: once the box is gone with the lock, the part reads as text.
    await setLock('lapsed');
    expect(within(screen.getByRole('region', { name: title })).queryByText('Not saved')).toBeNull();
    expect(screen.queryByRole('textbox', { name: box })).not.toBeInTheDocument();
  });

  it('saves with Enter in a field of any part', async () => {
    const user = userEvent.setup();
    await mount();
    await setLock('editing');
    await press('Change Report numbers');
    await user.type(await screen.findByRole('textbox', { name: /^Local number/ }), 'L-78{Enter}');
    await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
  });

  it('opens a closed part for the error the server finds in it', async () => {
    const { ApiProblem } = await import('../../api/problems');
    saveIncident.mockRejectedValue(
      new ApiProblem(400, {
        code: 'validation',
        title: 'Validation failed',
        errors: { 'Details.CfsNum': ['The CFS number is in use.'] },
      }),
    );
    await mount();
    await setLock('editing');
    await press('Save');
    expect(await screen.findByRole('textbox', { name: /^CFS number/ })).toBeInTheDocument();
    expect(partButton('Close Report numbers')).not.toBeInTheDocument();
    // The summary's link ends at the field.
    await userEvent.click(screen.getByRole('link', { name: /^CFS number/ }));
    await waitFor(() => expect(field(/^CFS number/)).toHaveFocus());
    // Nothing was typed: with the edit over, neither the field nor a summary that links to it is left.
    await setLock('view');
    expect(field(/^CFS number/)).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /^CFS number/ })).not.toBeInTheDocument();
  });

  it('asks before Release while anything typed would go: the form’s own values, and a NIBRS entry', async () => {
    await mount();
    await setLock('editing');
    await press('Pick a drug type');
    await press('Release');
    expect(await screen.findByRole('alertdialog')).toHaveTextContent(/NIBRS entry/);
  });

  it('keeps every section’s heading, and the place a link names, on the page read or edited, each once', async () => {
    await mount();
    const reading = headingsOnPage();
    expect(new Set(reading).size).toBe(reading.length);
    // The readiness links and the error summary end at an id that is there while the report is read.
    await screen.findByText(/2300 E Wrenfield Blvd/);
    expect(document.getElementById('incident-location')).toHaveTextContent('2300 E Wrenfield Blvd');
    await setLock('editing');
    const editing = headingsOnPage();
    expect(editing).toEqual(reading);
    expect(document.getElementById('incident-location')).toHaveTextContent('2300 E Wrenfield Blvd');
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
    await press('Change Report numbers');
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

  it('keeps typed values on screen after a lapsed or lost lock, also while Modify takes it again', async () => {
    const user = userEvent.setup();
    await mount();
    await setLock('editing');
    await press('Change Report numbers');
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
    // Said to be not saved, with no button that would hide it; the parts nobody changed read as text again.
    expect(screen.getByText('Not saved')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^(Change|Close) / })).not.toBeInTheDocument();
    expect(field(/^Description/)).not.toBeInTheDocument();
    // The numbers are on the page once.
    expect(screen.queryByText('CFS-26-018834')).not.toBeInTheDocument();
    expect(screen.getAllByRole('heading', { name: 'Report numbers' })).toHaveLength(1);
  });

  it('puts the focus on the bar’s first button after Modify, whose own button is gone', async () => {
    await mount();
    await press('Modify');
    await waitFor(() => expect(partButton('Release')).toHaveFocus());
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
    await screen.findByRole('button', { name: 'Release' });
    await later();
    await user.keyboard('said he saw');
    expect(supplement).toHaveValue('The caller said he saw');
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
    await screen.findByRole('button', { name: 'Change Report numbers' });
    await later();
    expect(heading).toHaveFocus();
  });

  it.each([
    ['Save or Release', 'view', /^Description/, 'sec-desc', 'Description'],
    ['Save or Release', 'view', /^CFS number/, 'sec-numbers', 'Report numbers'],
    ['a lapsed lock', 'lapsed', /^Description/, 'sec-desc', 'Description'],
  ] as const)(
    'takes the focus, after %s (%s), from a field of the form to where the report says that part',
    async (_, mode, name, headingId, part) => {
      await mount();
      await setLock('editing');
      await press(`Change ${part}`);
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

  it('moves the focus to the bar when Modify takes the lock again, and not into the fields that stayed', async () => {
    const user = userEvent.setup();
    await mount();
    await setLock('editing');
    await press('Change Report numbers');
    await user.type(await screen.findByRole('textbox', { name: /^CFS number/ }), '-X');
    await setLock('lapsed');
    await press('Modify');
    await waitFor(() => expect(partButton('Release')).toHaveFocus());
    expect(field(/^CFS number/)).toHaveValue('CFS-26-018834-X');
  });

  it('reads like a report again after a lapsed lock with nothing typed', async () => {
    await mount();
    await setLock('editing');
    await press('Change Report numbers');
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
