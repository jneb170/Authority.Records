// The supplements' reviews on the incident's narratives (classic retirement B4): the classic incident page showed each
// reviewed supplement's review under it, and a reviewer who cannot read cases decided it there, so the React incident
// hands the narratives section the case page's review panel. The screen's own children are stood in for, as in
// IncidentScreen.pseudonym.test.tsx; the narratives section records the owner it is given.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import type { NarrativeOwner } from '../../components/NarrativesSection';
import type { Narrative } from '../../api/narratives';

const state = vi.hoisted(() => ({
  owner: undefined as unknown,
  panels: [] as Record<string, unknown>[],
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
      status: 'Closed',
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
  incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
}));
vi.mock('./nibrs/NibrsSection', () => ({ NibrsSection: () => null }));
vi.mock('./review/ReviewSlot', () => ({ ReviewSlot: () => <p data-testid="review-slot">none</p> }));
vi.mock('../../components/NarrativesSection', () => ({
  NarrativesSection: ({ owner }: { owner: NarrativeOwner }) => {
    state.owner = owner;
    return null;
  },
}));
vi.mock('../cases/SupplementReview', async (original) => ({
  ...(await original<typeof import('../cases/SupplementReview')>()),
  SupplementReviewPanel: (props: Record<string, unknown>) => {
    state.panels.push(props);
    return <p>review of {String((props.narrative as Narrative).title)}</p>;
  },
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
  ['../../components/LocationPicker', 'LocationPicker'],
] as const) {
  vi.doMock(path, async (original) => ({ ...(await original<object>()), [name]: () => null }));
}

const { IncidentScreen } = await import('./IncidentScreen');

const narrative = (over: Partial<Narrative>): Narrative =>
  ({
    id: 'n-1',
    recordNumber: 7,
    title: 'Follow-up supplement',
    content: 'Spoke to the neighbour.',
    isSupplement: true,
    supplementReviewStatus: 'Pending',
    ...over,
  }) as Narrative;

async function owner(): Promise<NarrativeOwner> {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" />
    </QueryClientProvider>,
  );
  await screen.findByTestId('review-slot');
  return state.owner as NarrativeOwner;
}

describe("the supplements' reviews on the incident (classic retirement B4)", () => {
  beforeEach(() => {
    state.owner = undefined;
    state.panels = [];
  });

  it('puts the review of a reviewed supplement under it, with the agency’s zone and clock and whether an editor is open', async () => {
    const { renderReview } = await owner();
    render(<>{renderReview?.(narrative({}), true)}</>);

    expect(screen.getByText('review of Follow-up supplement')).toBeInTheDocument();
    expect(state.panels).toHaveLength(1);
    expect(state.panels[0]).toMatchObject({
      incidentId: '11111111-1111-4111-8111-111111111111',
      zone: 'America/Chicago',
      clock: '24h',
      editing: true,
    });
    expect((state.panels[0]?.narrative as Narrative | undefined)?.id).toBe('n-1');
  });

  it('shows none under a narrative, or a supplement the agency did not catch for review', async () => {
    const { renderReview } = await owner();

    expect(renderReview?.(narrative({ isSupplement: false, supplementReviewStatus: null }), false)).toBeNull();
    expect(renderReview?.(narrative({ supplementReviewStatus: 'NotRequired' }), false)).toBeNull();
    expect(renderReview?.(narrative({ supplementReviewStatus: null }), false)).toBeNull();
    expect(state.panels).toHaveLength(0);
  });
});
