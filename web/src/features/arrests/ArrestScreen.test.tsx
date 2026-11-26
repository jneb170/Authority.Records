// The arrest record mounted with its record and the agency settings as fixtures: the router, the session and the API
// are replaced, so this checks what the screen shows from what the API returns.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Arrest } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: {},
};
let user = {
  userId: 'me',
  permissions: ['arrest.read', 'arrest.write', 'charge.read', 'records.read', 'incident.read'],
};
let record: Arrest;

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => vi.fn(),
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestQuery: (id: string) => ({ queryKey: ['arrests', 'detail', id], queryFn: () => Promise.resolve(record) }),
  arrestChargesQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'charges'],
    queryFn: () =>
      Promise.resolve([
        {
          chargeId: 'c1',
          offenseName: 'Robbery',
          levelLabel: 'Felony 2',
          statuteLabel: 'PC 29.02',
          dpsOffenseCode: '12990003',
          nibrsLabel: '120',
          isActive: true,
          isCitationEligible: false,
          linkedAtUtc: '2026-11-20T20:31:00',
          ucrCode: '120',
          chargeLevel: 'Felony',
        },
      ]),
  }),
  arrestIncidentsQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'incidents'],
    queryFn: () => Promise.resolve([]),
  }),
  arrestNarrativesQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'narratives'],
    queryFn: () => Promise.resolve([]),
  }),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  picklistSettingQuery: (type: string) => ({
    queryKey: ['setting', type],
    queryFn: () => Promise.resolve({ picklistType: type, isRequired: false }),
  }),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', ids],
    queryFn: () => Promise.resolve({ other: 'Officer Diaz' }),
  }),
}));

const { ArrestScreen } = await import('./ArrestScreen');

const id = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const base: Arrest = {
  id,
  recordNumber: 30001,
  agencyId: 'a',
  jurisdictionId: 'j',
  nameId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  nameRecordNumber: 10001,
  suspectName: 'Doe, John',
  arrestedAt: '2026-11-20T14:30:00',
  arrestedAtZone: 'CST',
  arrestedAtTimeUnknown: false,
  arrestNum: 'AR-1',
  status: 'Open',
  isFinalized: false,
  isLocked: false,
  lockedByUserId: null,
  createdBy: 'other',
  modifiedBy: null,
  createdAtUtc: '2026-11-20T20:31:00',
  updatedAtUtc: '2026-11-20T20:31:00',
  atTimeOfName: {
    sourceNameId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
    sourceNameRecordNumber: 10001,
    nameType: 'Person',
    lastOrBusinessName: 'Doe',
    firstName: 'John',
    dateOfBirth: '1990-11-21T00:00:00',
    socialSecurityNumber: '***-**-1234',
    isCitizen: false,
  },
};

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ArrestScreen id={id} />
    </QueryClientProvider>,
  );
}

describe('the arrest record', () => {
  beforeEach(() => {
    record = base;
    user = {
      userId: 'me',
      permissions: ['arrest.read', 'arrest.write', 'charge.read', 'records.read', 'incident.read'],
    };
  });

  it('shows the arrest as recorded: its time on the clock with its zone, the SSN only as the mask', async () => {
    const { container } = mount();
    expect(await screen.findByRole('heading', { level: 1, name: 'Doe, John' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Arrested at' })).toHaveValue('Nov 20, 2026, 14:30 CST');
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-1234');
    expect(screen.getByRole('textbox', { name: 'Age at arrest (computed)' })).toHaveValue('35');
    expect(await screen.findByText('Robbery')).toBeInTheDocument();
    expect(screen.getByText('Felony 2 · PC 29.02 · DPS 12990003 · NIBRS 120')).toBeInTheDocument();
    expect(screen.getByText(/by Officer Diaz/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Modify/ })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers no Modify on a closed arrest, and says why', async () => {
    record = { ...base, status: 'Closed' };
    mount();
    expect(await screen.findByText('This arrest is closed, so it can no longer be edited.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull();
  });

  it('offers no Modify without arrest.write', async () => {
    user = { userId: 'me', permissions: ['arrest.read'] };
    mount();
    expect(await screen.findByText('You can read this arrest but not edit it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull();
    expect(screen.getByText(/cannot read charges/)).toBeInTheDocument();
  });

  it('cannot edit an arrest with no linked name, and points to where it can be fixed', async () => {
    record = { ...base, nameId: null };
    mount();
    expect(await screen.findByText(/has no linked name/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull();
  });

  it('says a date-only arrest has no time of day', async () => {
    record = { ...base, arrestedAt: '2026-11-19T00:00:00', arrestedAtTimeUnknown: true };
    mount();
    expect(await screen.findByRole('textbox', { name: 'Arrested at' })).toHaveValue('Nov 19, 2026, time unknown');
  });
});
