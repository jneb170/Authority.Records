// Victim pseudonyms on the incident's own description (roadmap 1.27 PR 2): the screen offers no change to a description the
// server showed with a victim's details replaced, and offers a user who may see the true name the server's correction.
// The screen's own children are stood in for, as in IncidentScreen.nibrsDraft.test.tsx.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';

const state = vi.hoisted(() => ({
  mode: 'view' as 'view' | 'editing',
  incident: {} as Record<string, unknown>,
}));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle', proceed: vi.fn(), reset: vi.fn() }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: () => true,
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
    startEditing: vi.fn(),
    stopEditing: vi.fn(),
    markReleased: vi.fn(),
  }),
}));
vi.mock('../../locks/LockBanner', () => ({ LockBanner: () => null }));
vi.mock('../../locks/AmendmentReasonDialog', () => ({ AmendmentReasonDialog: () => null }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentQuery: () => ({ queryKey: ['incident-under-test'], queryFn: () => state.incident }),
  incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
}));
vi.mock('./nibrs/NibrsSection', () => ({ NibrsSection: () => null }));
vi.mock('./review/ReviewSlot', () => ({ ReviewSlot: () => <p data-testid="submit-hold">none</p> }));

for (const [path, name] of [
  ['./review/ReopenRequestSlot', 'ReopenRequestSlot'],
  ['./LifecycleBar', 'LifecycleBar'],
  ['./StateBanners', 'StateBanners'],
  ['./ReadinessPanel', 'ReadinessPanel'],
  ['./DuplicateWarning', 'DuplicateWarning'],
  ['./PeopleSection', 'PeopleSection'],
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

const incident = (over: Record<string, unknown>) => ({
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
  details: { incidentNum: '26-004101', description: 'Alma Pseudovictim called.', cfsNum: '', localNum: '' },
  descriptionWithheld: false,
  descriptionWithPseudonym: null,
  ...over,
});

async function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" />
    </QueryClientProvider>,
  );
  await screen.findByTestId('submit-hold');
}

/** The form's Description field: on the page while the report is edited. */
const descriptionField = () => screen.getByRole('textbox', { name: /^Description/ });

describe('the incident description and victim pseudonyms (roadmap 1.27)', () => {
  it('keeps a description shown with a victim’s details replaced as text while editing, and says why', async () => {
    state.mode = 'editing';
    state.incident = incident({
      details: { incidentNum: '26-004101', description: '[A.B.] called.', cfsNum: '', localNum: '' },
      descriptionWithheld: true,
    });
    await mount();
    // It reads as it does before Modify: no field, and no button that would open one.
    expect(screen.getByText('[A.B.] called.')).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /^Description/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Change Description' })).not.toBeInTheDocument();
    expect(screen.getByText(/Only a user who may see the victim’s name can change it/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Replace the victim’s details/ })).not.toBeInTheDocument();
  });

  it('offers a user who sees the true name the server’s correction, which fills the field', async () => {
    state.mode = 'editing';
    state.incident = incident({ descriptionWithPseudonym: '[A.B.] called.' });
    await mount();
    // Said and offered without opening the part; the correction opens it, as something not saved.
    expect(screen.queryByRole('textbox', { name: /^Description/ })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Replace the victim’s details with the pseudonym/ }));
    const description = descriptionField();
    expect(description).not.toHaveAttribute('readonly');
    expect(description).toHaveValue('[A.B.] called.');
    expect(screen.getByRole('button', { name: /Replace the victim’s details/ })).toBeDisabled();
  });

  it('says, outside editing, that the description names a victim and editing corrects it', async () => {
    state.mode = 'view';
    state.incident = incident({ descriptionWithPseudonym: '[A.B.] called.' });
    await mount();

    expect(screen.getByText(/Edit it to replace their details with the pseudonym/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Replace the victim’s details/ })).not.toBeInTheDocument();
    // While the report is read the description is text, not a field (roadmap 4.13, D4).
    expect(screen.getByText('Alma Pseudovictim called.')).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /^Description/ })).not.toBeInTheDocument();
  });

  it('says of a description read with a victim’s details replaced that it is kept as recorded', async () => {
    state.mode = 'view';
    state.incident = incident({
      details: { incidentNum: '26-004101', description: '[A.B.] called.', cfsNum: '', localNum: '' },
      descriptionWithheld: true,
    });
    await mount();

    expect(screen.getByText('[A.B.] called.')).toBeInTheDocument();
    expect(screen.getByText(/Only a user who may see the victim’s name can change it/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /^Description/ })).not.toBeInTheDocument();
  });
});
