// The report's Save waits while a subform holds input that the Save would strand (roadmap 1.23 PR 6a, the owner's
// ruling on question 4): a NIBRS editor, which saves under the report's lock that Save lets go, and on an approved
// report a person being added or edited, which the amendment that Save ends allows. The screen's own children are stood
// in for, so the test is about the wiring in IncidentScreen alone.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { sectionsOnScreen } from '../../layout/screenSections';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle', proceed: vi.fn(), reset: vi.fn() }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: (_user: unknown, permission: string) => permission === 'records.read',
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      lockTimeoutSeconds: 600,
      hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
      ambiguousLocalTime: 'ask',
    },
    error: null,
  }),
}));
vi.mock('../../locks/useRecordLock', () => ({
  isTransient: () => false,
  useRecordLock: () => ({
    mode: 'editing',
    takenOver: false,
    noteActivity: vi.fn(),
    startEditing: vi.fn(),
    stopEditing: vi.fn(),
    markReleased: vi.fn(),
  }),
}));
let saveBlocked: string | undefined = 'not rendered';
// The handlers the screen gives useShortcuts: the Save hotkey does something only while `save` is one.
let offered: { save?: unknown } = {};
vi.mock('../../layout/shortcuts', async (original) => {
  const actual = await original<typeof import('../../layout/shortcuts')>();
  return {
    ...actual,
    useShortcuts: (handlers: Parameters<typeof actual.useShortcuts>[0]) => {
      offered = handlers;
      return actual.useShortcuts(handlers);
    },
  };
});
vi.mock('../../locks/LockBanner', () => ({
  LockBanner: (props: { saveBlocked?: string }) => {
    saveBlocked = props.saveBlocked;
    return <p data-testid="banner">{props.saveBlocked ?? 'Save'}</p>;
  },
}));
let reviewStatus = 'None';
const saveIncident = vi.fn();
vi.mock('../../locks/AmendmentReasonDialog', () => ({ AmendmentReasonDialog: () => null }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentQuery: () => ({
    queryKey: ['incident-under-test'],
    queryFn: () => ({
      id: '11111111-1111-4111-8111-111111111111',
      recordNumber: 41,
      status: 'Draft',
      reviewStatus,
      isDeleted: false,
      isVoided: false,
      isLocked: false,
      version: 1,
      createdAtUtc: '2026-12-01T10:00:00Z',
      updatedAtUtc: '2026-12-01T10:00:00Z',
      details: { incidentNum: '26-004101', description: '', cfsNum: '', localNum: '' },
    }),
  }),
  saveIncident: (...args: unknown[]) => saveIncident(...args),
  incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
}));
vi.mock('./nibrs/NibrsSection', () => ({
  NibrsSection: ({ headingId, onDraft }: { headingId: string; onDraft: (draft: boolean) => void }) => (
    <>
      <h2 id={headingId} tabIndex={-1}>
        NIBRS
      </h2>
      <button onClick={() => onDraft(true)}>Start a NIBRS entry</button>
      <button onClick={() => onDraft(false)}>Discard the NIBRS entry</button>
    </>
  ),
}));
vi.mock('./PeopleSection', () => ({
  PeopleSection: ({
    onDraft,
    onEditDraft,
  }: {
    onDraft: (draft: boolean) => void;
    onEditDraft: (draft: boolean) => void;
  }) => (
    <>
      <button onClick={() => onDraft(true)}>Start adding a person</button>
      <button onClick={() => onDraft(false)}>Discard the person</button>
      <button onClick={() => onEditDraft(true)}>Change a person's row</button>
      <button onClick={() => onEditDraft(false)}>Cancel the row</button>
    </>
  ),
}));
vi.mock('./FamilyViolenceSection', () => ({
  FamilyViolenceSection: ({ onDraft }: { onDraft: (draft: boolean) => void }) => (
    <>
      <button onClick={() => onDraft(true)}>Answer the family violence section</button>
      <button onClick={() => onDraft(false)}>Cancel the family violence section</button>
    </>
  ),
}));
// Close waits with Save: the bar is told what for.
let closeHeldBy: string | undefined;
vi.mock('./LifecycleBar', () => ({
  LifecycleBar: (props: { heldBy?: string }) => {
    closeHeldBy = props.heldBy;
    return null;
  },
}));
for (const [path, name] of [
  ['./review/ReopenRequestSlot', 'ReopenRequestSlot'],
  ['./StateBanners', 'StateBanners'],
  ['./ReadinessPanel', 'ReadinessPanel'],
  ['./review/ReviewSlot', 'ReviewSlot'],
  ['./DuplicateWarning', 'DuplicateWarning'],
  ['./OffensesSection', 'OffensesSection'],
  ['./LinkedRecordsSections', 'IncidentArrestsSection'],
  ['../property/IncidentPropertySection', 'IncidentPropertySection'],
  ['../evidence/DigitalEvidenceCard', 'DigitalEvidenceCard'],
  ['../evidence/HoldsPanel', 'ReportHolds'],
  ['../cases/IncidentCaseCard', 'IncidentCaseCard'],
  ['../../components/NarrativesSection', 'NarrativesSection'],
  ['../../components/LocationPicker', 'LocationPicker'],
] as const) {
  vi.doMock(path, async (original) => ({ ...(await original<object>()), [name]: () => null }));
}

const { IncidentScreen } = await import('./IncidentScreen');

async function mount(status: string) {
  reviewStatus = status;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" />
    </QueryClientProvider>,
  );
  await screen.findByTestId('banner');
}

const press = (name: string) => userEvent.click(screen.getByRole('button', { name }));
/** The form the bar's Save submits, by its id. */
const form = () => document.getElementById('incident') as HTMLFormElement;

describe('the report’s Sections menu (roadmap 1.23 D18)', () => {
  it('offers the sections on the page in its order, each with a heading that takes the focus', async () => {
    await mount('None');
    const sections = sectionsOnScreen();
    expect(sections.map((s) => s.label)).toEqual([
      'Narratives',
      'Description',
      'People',
      'Offenses',
      'Attachments',
      'NIBRS',
      'When and where',
      'Record',
      'Report numbers',
      'Officers',
    ]);
    for (const { id } of sections) expect(document.getElementById(id)).toHaveAttribute('tabindex', '-1');
    expect(screen.getByRole('button', { name: 'Sections' })).toBeVisible();
  });

  it('says how many fields of a section need fixing after a save is refused', async () => {
    await mount('None');
    const errors = () => sectionsOnScreen().flatMap((s) => (s.errors ? [[s.label, s.errors]] : []));
    expect(errors()).toEqual([]);
    fireEvent.change(screen.getByRole('textbox', { name: /CFS number/ }), { target: { value: '9'.repeat(31) } });
    form().requestSubmit();
    await waitFor(() => expect(errors()).toEqual([['Report numbers', 1]]));
    expect(saveIncident).not.toHaveBeenCalled();
  });
});

describe('the report’s Save while a subform holds input', () => {
  it('keeps the incident number read only while the rest of the report is being edited', async () => {
    await mount('None');
    expect(offered.save).toBeTypeOf('function'); // editing
    expect(screen.getByRole('textbox', { name: /Incident number/ })).toHaveAttribute('readonly');
    expect(screen.getByRole('textbox', { name: /CFS number/ })).not.toHaveAttribute('readonly');
  });

  it('waits for a NIBRS entry being written, with the reason, and Enter in a field does not save', async () => {
    await mount('None');
    expect(saveBlocked).toBeUndefined();
    expect(offered.save).toBeTypeOf('function');

    await press('Start a NIBRS entry');
    expect(saveBlocked).toMatch(/^Save or cancel the NIBRS entry first/);
    expect(offered.save).toBeUndefined(); // Alt+S does nothing
    const submitted = vi.fn();
    form().addEventListener('submit', submitted);
    form().requestSubmit();
    expect(submitted).toHaveBeenCalledTimes(1);
    expect(submitted.mock.calls[0]?.[0]).toHaveProperty('defaultPrevented', true);
    await act(async () => {}); // a save, had one started, would have been sent by now
    expect(saveIncident).not.toHaveBeenCalled();

    await press('Discard the NIBRS entry');
    expect(saveBlocked).toBeUndefined();
    expect(offered.save).toBeTypeOf('function');
  });

  it('waits for the family violence section being filled in, and so does Close', async () => {
    await mount('None');
    await press('Answer the family violence section');
    expect(saveBlocked).toMatch(/^Save or cancel the family violence section first/);
    expect(offered.save).toBeUndefined();
    expect(closeHeldBy).toBe('the family violence section');
    await press('Cancel the family violence section');
    expect(saveBlocked).toBeUndefined();
    expect(offered.save).toBeTypeOf('function');
    expect(closeHeldBy).toBeUndefined();
  });

  it('waits for a person being added or edited on an approved report, whose Save ends the amendment', async () => {
    await mount('Approved');
    await press('Start adding a person');
    expect(saveBlocked).toMatch(/^Save or cancel the person first/);
    expect(offered.save).toBeUndefined();
    await press('Discard the person');
    expect(saveBlocked).toBeUndefined();
    await press("Change a person's row");
    expect(saveBlocked).toMatch(/^Save or cancel the person first/);
    await press('Cancel the row');
    expect(saveBlocked).toBeUndefined();
  });

  it('does not wait for a person on a report that is not approved: the person is saved under no lock', async () => {
    await mount('None');
    await press('Start adding a person');
    await press("Change a person's row");
    expect(saveBlocked).toBeUndefined();
  });
});
