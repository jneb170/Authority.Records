// The incident screen's wiring of its officers of record (post-MVP item 1): the section is shown the report's officers,
// a change it stages marks the report changed and goes whole with the Save, and a Save with nothing staged leaves them as
// they are (officers: null). The screen's own children are stood in for, so the test is about IncidentScreen alone.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';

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
vi.mock('../../locks/LockBanner', () => ({
  LockBanner: (props: { saveBlocked?: string }) => <p data-testid="banner">{props.saveBlocked ?? 'Save'}</p>,
}));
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
      reviewStatus: 'None',
      isDeleted: false,
      isVoided: false,
      isLocked: false,
      version: 1,
      createdAtUtc: '2026-12-01T10:00:00Z',
      updatedAtUtc: '2026-12-01T10:00:00Z',
      details: { incidentNum: '26-004101', description: '', cfsNum: '', localNum: '' },
      officers: [{ role: 'Reporting', userId: 'me', name: 'Oscar Officer', badgeNumber: '1234', otherAgency: null }],
    }),
  }),
  saveIncident: (...args: unknown[]) => saveIncident(...args),
  incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
  incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
}));
// The section is stood in for: it shows what the screen passes it and stages a change through onChange.
vi.mock('./OfficersSection', () => ({
  OfficersSection: ({
    officers,
    onChange,
  }: {
    officers: { role: string; userId?: string | null; name: string }[];
    onChange: (next: unknown[]) => void;
  }) => (
    <>
      <p data-testid="officers">{officers.map((o) => `${o.role}:${o.name}`).join(', ')}</p>
      <button
        type="button"
        onClick={() =>
          onChange([
            { role: 'Reporting', userId: 'u-olga', name: 'Olga Officer' },
            { role: 'Assisting', userId: null, name: 'Tom Trooper', otherAgency: 'Texas DPS', badgeNumber: 'T-5' },
          ])
        }
      >
        Stage officers
      </button>
    </>
  ),
}));
for (const [path, name] of [
  ['./nibrs/NibrsSection', 'NibrsSection'],
  ['./PeopleSection', 'PeopleSection'],
  ['./review/ReopenRequestSlot', 'ReopenRequestSlot'],
  ['./LifecycleBar', 'LifecycleBar'],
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

async function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id="11111111-1111-4111-8111-111111111111" />
    </QueryClientProvider>,
  );
  await screen.findByTestId('banner');
  return client;
}

const form = () => screen.getByRole<HTMLFormElement>('form', { name: 'Incident details' });
const sentBody = () => saveIncident.mock.calls.at(-1)?.[1] as { officers?: unknown } | undefined;

describe('the officers of record on the incident screen', () => {
  beforeEach(() => saveIncident.mockReset().mockResolvedValue(undefined));

  it('shows the report’s officers and sends none when nothing was staged', async () => {
    await mount();
    expect(screen.getByTestId('officers')).toHaveTextContent('Reporting:Oscar Officer');
    await act(async () => form().requestSubmit());
    expect(saveIncident).toHaveBeenCalledTimes(1);
    expect(sentBody()?.officers).toBeNull();
  });

  it('sends what was staged whole, an agency user by id alone and an outside officer by what was typed', async () => {
    const client = await mount();
    const marks = ['restrictions', 'incidents', '11111111-1111-4111-8111-111111111111', 'marks'];
    client.setQueryData(marks, { categories: [], canRestrict: false });
    await userEvent.click(screen.getByRole('button', { name: 'Stage officers' }));
    expect(screen.getByTestId('officers')).toHaveTextContent('Reporting:Olga Officer, Assisting:Tom Trooper');
    await act(async () => form().requestSubmit());
    expect(sentBody()?.officers).toEqual([
      { role: 'Reporting', userId: 'u-olga' },
      { role: 'Assisting', name: 'Tom Trooper', otherAgency: 'Texas DPS', badgeNumber: 'T-5' },
    ]);
    // Saved, the staged list is let go: the section shows the report as read again.
    await waitFor(() => expect(screen.getByTestId('officers')).toHaveTextContent('Reporting:Oscar Officer'));
    // The date it happened, saved with it, can mark it Juvenile: the line at its top is read again.
    expect(client.getQueryState(marks)?.isInvalidated).toBe(true);
  });
});
