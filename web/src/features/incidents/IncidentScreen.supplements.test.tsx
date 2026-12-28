// Supplements written on the incident (post-MVP item 3, Documents/specs/supplements-from-the-incident.md): the narratives
// card writes supplements, outside Modify and without the report's lock, exactly when the report's review says this user
// may write one now (actions.canWriteSupplement), and keeps the report's own narrative owner otherwise. The screen's own
// children are stood in for, as in IncidentScreen.supplementReview.test.tsx; the narratives section records its owner.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';
import type { NarrativeOwner } from '../../components/NarrativesSection';
import type { Narrative } from '../../api/narratives';

const state = vi.hoisted(() => ({
  owner: undefined as unknown,
  panels: [] as Record<string, unknown>[],
  canWriteSupplement: true,
  status: 'Closed',
  reviewStatus: 'Approved' as string | null,
  lockMode: 'view',
  posted: [] as unknown[],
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
    mode: state.lockMode,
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
      status: state.status,
      reviewStatus: state.reviewStatus,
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
    queryKey: ['review', state.canWriteSupplement],
    queryFn: () => ({
      reviewStatus: 'Approved',
      reviewStatusLabel: 'Approved',
      approvalRequired: true,
      history: [],
      amendments: [],
      reopenRequests: [],
      actions: {
        canWriteSupplement: state.canWriteSupplement,
        cannotWriteSupplementReason: state.canWriteSupplement ? null : 'Supplements on this report are written by …',
        modifyNeedsAmendment: true,
        closeNeedsApproval: false,
        openNeedsApproval: false,
      },
    }),
  }),
  addSupplement: (...args: unknown[]) => {
    state.posted.push(args);
    return Promise.resolve();
  },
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
    title: 'Supplement',
    content: 'Canvassed the block.',
    isSupplement: true,
    supplementReviewStatus: 'NotSubmitted',
    createdBy: 'me',
    ...over,
  }) as Narrative;

/** The owner the narratives card is given once the review has answered (its add label tells the two owners apart). */
async function owner(): Promise<NarrativeOwner> {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" />
    </QueryClientProvider>,
  );
  await screen.findByTestId('review-slot');
  await waitFor(() => expect(client.getQueryState(['review', state.canWriteSupplement])?.status).toBe('success'));
  await waitFor(() => expect(state.owner).toBeDefined());
  return state.owner as NarrativeOwner;
}

describe('supplements written on the incident (post-MVP item 3)', () => {
  beforeEach(() => {
    state.owner = undefined;
    state.panels = [];
    state.posted = [];
    state.canWriteSupplement = true;
    state.status = 'Closed';
    state.reviewStatus = 'Approved';
    state.lockMode = 'view';
  });

  it('writes supplements on a closed report the server says this user may supplement, outside Modify', async () => {
    await owner();
    await waitFor(() => expect((state.owner as NarrativeOwner).addLabel).toBe('Write supplement'));
    const given = state.owner as NarrativeOwner;

    expect(given.isEditing).toBe(true);
    expect(given.mayDelete).toBe(false);
    expect(given.offersModify).toBe(false);
    expect(given.defaultTitle).toBe('Supplement');

    await given.add('Supplement', 'Canvassed the block.', null);
    expect(state.posted).toEqual([
      ['11111111-1111-4111-8111-111111111111', 'Supplement', 'Canvassed the block.', null],
    ]);
  });

  it('lets the writer edit only the supplements they wrote, never the report\u2019s narratives', async () => {
    await owner();
    await waitFor(() => expect((state.owner as NarrativeOwner).addLabel).toBe('Write supplement'));
    const { canEditItem } = state.owner as NarrativeOwner;

    expect(canEditItem?.(narrative({}))).toBe(true);
    expect(canEditItem?.(narrative({ createdBy: 'someone-else' }))).toBe(false);
    expect(canEditItem?.(narrative({ isSupplement: false }))).toBe(false);
  });

  it('keeps the report\u2019s own narratives, read only, where the server refuses this user a supplement', async () => {
    state.canWriteSupplement = false;
    const given = await owner();

    expect(given.addLabel).toBeUndefined();
    expect(given.isEditing).toBe(false);
  });

  it('keeps the supplement review under each supplement it writes', async () => {
    await owner();
    await waitFor(() => expect((state.owner as NarrativeOwner).addLabel).toBe('Write supplement'));
    const { renderReview } = state.owner as NarrativeOwner;
    render(<>{renderReview?.(narrative({ supplementReviewStatus: 'Pending' }), false)}</>);

    expect(screen.getByText('review of Supplement')).toBeInTheDocument();
  });

  it('keeps the report’s own narratives in Modify on an open report not approved, and points to Modify outside it', async () => {
    state.status = 'Open';
    state.reviewStatus = 'NotRequired';
    await owner();
    await waitFor(() => expect((state.owner as NarrativeOwner).addLabel).toBe('Write supplement'));
    expect(
      screen.getByText('Write a supplement below, or press Modify to add to the report’s own narratives.'),
    ).toBeInTheDocument();

    state.owner = undefined;
    state.lockMode = 'editing';
    const given = await owner();
    expect(given.addLabel).toBeUndefined();
    expect(given.isEditing).toBe(true);
  });

  it('keeps the kind text was typed as in the add form until it is added or discarded, across Modify', async () => {
    state.status = 'Open';
    state.reviewStatus = 'NotRequired';
    state.lockMode = 'editing';
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <IncidentScreen id="11111111-1111-4111-8111-111111111111" />
      </QueryClientProvider>,
    );
    // The lock's mode is read when the screen renders: a changed review read renders it again.
    let reads = 0;
    const rerender = () =>
      act(() => client.setQueryData(['review', true], (read: object) => ({ ...read, reads: ++reads })));
    await waitFor(() => expect(client.getQueryState(['review', true])?.status).toBe('success'));
    await waitFor(() => expect((state.owner as NarrativeOwner | undefined)?.isEditing).toBe(true));
    expect((state.owner as NarrativeOwner).addLabel).toBeUndefined();

    // A report narrative typed in Modify, then the report saved: still the report's, not a supplement.
    act(() => (state.owner as NarrativeOwner).onAddHasText?.(true));
    state.lockMode = 'view';
    rerender();
    await waitFor(() => expect((state.owner as NarrativeOwner).isEditing).toBe(false));
    expect((state.owner as NarrativeOwner).addLabel).toBeUndefined();

    // Added or discarded, the card writes supplements again.
    act(() => (state.owner as NarrativeOwner).onAddHasText?.(false));
    await waitFor(() => expect((state.owner as NarrativeOwner).addLabel).toBe('Write supplement'));

    // A supplement typed outside Modify stays one when Modify is pressed.
    act(() => (state.owner as NarrativeOwner).onAddHasText?.(true));
    state.lockMode = 'editing';
    rerender();
    await waitFor(() => expect(screen.getByText(/Your supplement is still below/)).toBeInTheDocument());
    expect(screen.queryByText(/press Modify to add/)).toBeNull();
    expect((state.owner as NarrativeOwner).addLabel).toBe('Write supplement');
  });
});
