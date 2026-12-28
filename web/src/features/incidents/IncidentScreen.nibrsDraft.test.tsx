// A NIBRS offense, victim or offender editor holding input (web-incidents PR 6, review thread on IncidentScreen), or the
// family violence section (post-MVP item 7): the screen must feed that draft to the leave guard (links inside the app), to
// beforeunload (closing the tab) and to the Submit hold. The screen's own children are stood in for, so the test is about
// the wiring in IncidentScreen alone.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';

type BlockerOptions = { shouldBlockFn: () => boolean; enableBeforeUnload: () => boolean };
let blocker: BlockerOptions | undefined;
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: (options: BlockerOptions) => {
    blocker = options;
    return { status: 'idle', proceed: vi.fn(), reset: vi.fn() };
  },
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: () => false,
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
    startEditing: vi.fn(),
    stopEditing: vi.fn(),
    markReleased: vi.fn(),
  }),
}));
vi.mock('../../locks/LockBanner', () => ({ LockBanner: () => null }));
vi.mock('../../locks/AmendmentReasonDialog', () => ({ AmendmentReasonDialog: () => null }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentQuery: () => ({
    queryKey: ['incident-under-test'],
    queryFn: () => ({
      id: '11111111-1111-4111-8111-111111111111',
      recordNumber: 41,
      status: 'Draft',
      reviewStatus: 'None',
      isDeleted: false,
      isVoided: false,
      isLocked: false,
      version: 1,
      createdAtUtc: '2026-12-01T10:00:00Z',
      updatedAtUtc: '2026-12-01T10:00:00Z',
      details: { incidentNum: '26-004101', description: '', cfsNum: '', localNum: '' },
    }),
  }),
  incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
}));
vi.mock('./nibrs/NibrsSection', () => ({
  NibrsSection: ({ onDraft }: { onDraft: (draft: boolean) => void }) => (
    <>
      <button onClick={() => onDraft(true)}>Start a NIBRS entry</button>
      <button onClick={() => onDraft(false)}>Discard the NIBRS entry</button>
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
vi.mock('./review/ReviewSlot', () => ({
  ReviewSlot: ({ hold }: { hold?: string }) => <p data-testid="submit-hold">{hold ?? 'none'}</p>,
}));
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

async function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" />
    </QueryClientProvider>,
  );
  await screen.findByTestId('submit-hold');
}

describe('a part of the incident screen that is saved by itself', () => {
  it.each([
    ['a NIBRS entry', 'Start a NIBRS entry', 'Discard the NIBRS entry'],
    ['the family violence section', 'Answer the family violence section', 'Cancel the family violence section'],
  ])(
    'holds the leave guard, beforeunload and Submit while %s has input, and releases all three',
    async (_, start, end) => {
      await mount();
      expect(blocker?.shouldBlockFn()).toBe(false);
      expect(blocker?.enableBeforeUnload()).toBe(false);
      expect(screen.getByTestId('submit-hold')).toHaveTextContent('none');

      await userEvent.click(screen.getByRole('button', { name: start }));
      expect(blocker?.shouldBlockFn()).toBe(true);
      expect(blocker?.enableBeforeUnload()).toBe(true);
      expect(screen.getByTestId('submit-hold')).toHaveTextContent('adding');

      await userEvent.click(screen.getByRole('button', { name: end }));
      expect(blocker?.shouldBlockFn()).toBe(false);
      expect(blocker?.enableBeforeUnload()).toBe(false);
      expect(screen.getByTestId('submit-hold')).toHaveTextContent('none');
    },
  );
});
