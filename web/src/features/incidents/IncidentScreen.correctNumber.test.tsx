// Correct incident number (the owner's ruling of 14 December 2026): offered in read mode to a user granted
// incident.correct-number, on a report that can still change and is not waiting for review; the correction it sends and
// what the report shows of the number it replaced. The screen's own children are stood in for, as in
// IncidentScreen.pseudonym.test.tsx.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';

const state = vi.hoisted(() => ({
  mode: 'view' as 'view' | 'editing',
  mayCorrect: true,
  incident: {} as Record<string, unknown>,
  correct: vi.fn<(...args: unknown[]) => Promise<unknown>>(),
}));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle', proceed: vi.fn(), reset: vi.fn() }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: (_user: unknown, permission: string) => permission !== 'incident.correct-number' || state.mayCorrect,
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
// The restrictions line is the shared panel's, tested on its own (components/RestrictionsPanel.test.tsx).
vi.mock('../../components/RestrictionsPanel', () => ({
  RestrictionsPanel: (props: object) => <span data-testid="restrictions">{JSON.stringify(props)}</span>,
}));
vi.mock('../../locks/LockBanner', () => ({ LockBanner: () => null }));
vi.mock('../../locks/AmendmentReasonDialog', () => ({ AmendmentReasonDialog: () => null }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentQuery: () => ({ queryKey: ['incident-under-test'], queryFn: () => state.incident }),
  incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
  correctIncidentNumber: (...args: unknown[]) => state.correct(...args),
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

const id = '11111111-1111-4111-8111-111111111111';
const incident = (over: Record<string, unknown> = {}) => ({
  id,
  recordNumber: 41,
  status: 'Open',
  reviewStatus: 'NotRequired',
  isDeleted: false,
  isVoided: false,
  isLocked: false,
  version: 1,
  createdAtUtc: '2026-12-01T10:00:00Z',
  updatedAtUtc: '2026-12-01T10:00:00Z',
  details: { incidentNum: '26-00I07', description: 'Theft.', cfsNum: '', localNum: '' },
  descriptionWithheld: false,
  descriptionWithPseudonym: null,
  ...over,
});

async function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id={id} />
    </QueryClientProvider>,
  );
  await screen.findByTestId('submit-hold');
}

const action = () => screen.queryByRole('button', { name: 'Correct incident number' });

beforeEach(() => {
  state.mode = 'view';
  state.mayCorrect = true;
  state.incident = incident();
  state.correct.mockReset();
  state.correct.mockResolvedValue(undefined);
});

describe('Correct incident number on the incident screen', () => {
  it('sends the corrected number and the reason, and says it was done', async () => {
    await mount();

    await userEvent.click(screen.getByRole('button', { name: 'Correct incident number' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Corrected incident number/ }), '26-00107');
    await userEvent.type(
      screen.getByRole('textbox', { name: /Why are you correcting it/ }),
      'Letter I for the digit 1.',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Correct number' }));

    expect(state.correct).toHaveBeenCalledWith(id, '26-00107', 'Letter I for the digit 1.');
    expect(await screen.findByText('Incident number corrected to 26-00107.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it.each([
    ['without the permission', () => (state.mayCorrect = false)],
    ['while editing', () => (state.mode = 'editing')],
    ['while the report waits for review', () => (state.incident = incident({ reviewStatus: 'Pending' }))],
    ['on a voided report', () => (state.incident = incident({ status: 'Voided', isVoided: true }))],
    ['on an archived report', () => (state.incident = incident({ status: 'Archived' }))],
    ['on a deleted report', () => (state.incident = incident({ isDeleted: true }))],
  ])('is not offered %s', async (_, arrange) => {
    arrange();
    await mount();
    expect(action()).not.toBeInTheDocument();
  });

  it('shows the number a correction replaced, when and why, to anyone who reads the report', async () => {
    state.mayCorrect = false;
    state.incident = incident({
      details: { incidentNum: '26-00107', description: 'Theft.', cfsNum: '', localNum: '' },
      previousIncidentNum: '26-00I07',
      numberCorrectionReason: 'Letter I for the digit 1.',
      numberCorrectedAtUtc: '2026-12-14T23:05:00Z',
    });
    await mount();

    expect(screen.getByText(/Number corrected from/)).toHaveTextContent(
      'Number corrected from 26-00I07 on Dec 14, 2026, 17:05 CST. Reason: Letter I for the digit 1.',
    );
    expect(action()).not.toBeInTheDocument();
  });
});

describe('the restrictions line on the incident screen', () => {
  it('is the incident’s, and is not asked for once the report is deleted', async () => {
    await mount();
    expect(JSON.parse(screen.getByTestId('restrictions').textContent)).toEqual({
      type: 'incidents',
      id,
      noun: 'incident',
      recordKey: ['incidents', 'detail', id],
    });
    cleanup();

    state.incident = incident({ isDeleted: true });
    await mount();
    expect(screen.queryByTestId('restrictions')).toBeNull();
  });
});
