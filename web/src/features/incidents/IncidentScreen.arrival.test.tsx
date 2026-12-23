// Arriving with ?edit=1 (the create screen's hand-over, and the classic incident page's ?autoModify=true, whose address
// redirects here since classic retirement B4) goes through Modify: a report the server says needs a reason asks why
// first, as the classic page did, rather than send a plain lock the server refuses; any other takes the lock at once.
// The screen's own children are stood in for, as in IncidentScreen.supplementReview.test.tsx.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';

const state = vi.hoisted(() => ({
  modifyNeedsAmendment: false,
  startEditing: vi.fn(),
  navigate: vi.fn(),
}));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => state.navigate,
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
    mode: 'view',
    takenOver: false,
    noteActivity: vi.fn(),
    startEditing: state.startEditing,
    stopEditing: vi.fn(),
    markReleased: vi.fn(),
  }),
}));
vi.mock('../../locks/LockBanner', () => ({ LockBanner: () => null }));
vi.mock('../../locks/AmendmentReasonDialog', () => ({
  AmendmentReasonDialog: ({ isOpen }: { isOpen: boolean }) => (isOpen ? <p>Say why you are changing it</p> : null),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentQuery: () => ({
    queryKey: ['incident-under-test'],
    queryFn: () => ({
      id: '11111111-1111-4111-8111-111111111111',
      recordNumber: 41,
      status: 'Open',
      reviewStatus: 'Approved',
      isDeleted: false,
      isVoided: false,
      isLocked: false,
      version: 1,
      createdAtUtc: '2026-12-01T10:00:00Z',
      updatedAtUtc: '2026-12-01T10:00:00Z',
      details: { incidentNum: '26-004101', description: 'A burglary.', cfsNum: '', localNum: '' },
      descriptionWithheld: false,
      descriptionWithPseudonym: null,
    }),
  }),
  incidentReviewQuery: () => ({
    queryKey: ['review'],
    queryFn: () => ({
      approvalRequired: true,
      amendments: [],
      history: [],
      actions: { modifyNeedsAmendment: state.modifyNeedsAmendment },
    }),
    enabled: false,
  }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
}));
vi.mock('./nibrs/NibrsSection', () => ({ NibrsSection: () => null }));
vi.mock('./review/ReviewSlot', () => ({ ReviewSlot: () => <p data-testid="review-slot">none</p> }));
vi.mock('../../components/NarrativesSection', () => ({ NarrativesSection: () => null }));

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
  ['../../components/LocationPicker', 'LocationPicker'],
] as const) {
  vi.doMock(path, async (original) => ({ ...(await original<object>()), [name]: () => null }));
}

const { IncidentScreen } = await import('./IncidentScreen');

async function arrive(startEditing: boolean) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" startEditing={startEditing} />
    </QueryClientProvider>,
  );
  await screen.findByTestId('review-slot');
}

describe('arriving with ?edit=1 (classic retirement B4)', () => {
  beforeEach(() => {
    state.modifyNeedsAmendment = false;
    state.startEditing.mockReset();
    state.navigate.mockReset();
  });

  it('asks why first on a report the server says needs a reason, as the classic ?autoModify=true did', async () => {
    state.modifyNeedsAmendment = true;
    await arrive(true);

    expect(await screen.findByText('Say why you are changing it')).toBeInTheDocument();
    expect(state.startEditing).not.toHaveBeenCalled();
    // The parameter is dropped either way, so Back and reload do not ask again.
    expect(state.navigate).toHaveBeenCalledWith(expect.objectContaining({ search: {}, replace: true }));
  });

  it('takes the lock at once on any other report, once', async () => {
    await arrive(true);

    await waitFor(() => expect(state.startEditing).toHaveBeenCalledTimes(1));
    expect(screen.queryByText('Say why you are changing it')).not.toBeInTheDocument();
  });

  it('takes nothing without ?edit=1', async () => {
    state.modifyNeedsAmendment = true;
    await arrive(false);

    expect(state.startEditing).not.toHaveBeenCalled();
    expect(screen.queryByText('Say why you are changing it')).not.toBeInTheDocument();
    expect(state.navigate).not.toHaveBeenCalled();
  });
});
