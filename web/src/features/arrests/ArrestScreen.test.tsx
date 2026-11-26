// The arrest record mounted with its record and the agency settings as fixtures: the router, the session and the API
// are replaced, so this checks what the screen shows from what the API returns.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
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
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
};
let user = {
  userId: 'me',
  permissions: ['arrest.read', 'arrest.write', 'charge.read', 'records.read', 'incident.read'],
};
let record: Arrest;
const saved: unknown[] = [];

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
  arrestLockRoutes: () => ({
    acquire: () => Promise.resolve(),
    renew: () => Promise.resolve(),
    release: () => Promise.resolve(),
    releaseUrl: '/api/v1/arrests/x/lock',
  }),
  saveArrest: (_id: string, body: unknown) => {
    saved.push(body);
    return Promise.resolve(undefined);
  },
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

/** The banner's Save (the form has one Save, in the lock banner). */
const firstSave = () => screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement;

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

  it('in edit mode, sends what the user changed and the rest as read, and passes axe', async () => {
    saved.length = 0;
    const { container } = mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    expect(await screen.findByText(/You are editing/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    const number = screen.getByRole('textbox', { name: 'Arrest number' });
    await userEvent.clear(number);
    await userEvent.type(number, 'AR-2');
    await userEvent.click(firstSave());
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      arrestNum: 'AR-2',
      arrestedAt: '2026-11-20T14:30:00',
      arrestedAtChoice: null,
      atTimeOfName: null,
      nameId: base.nameId,
    });
  });

  it('asks again which of a repeated hour once the time is changed, never reusing the old answer', async () => {
    saved.length = 0;
    record = { ...base, arrestedAt: '2026-11-01T01:30:00', arrestedAtZone: 'CDT' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await screen.findByText(/You are editing/);
    fireEvent.change(screen.getByLabelText(/^Arrested at/), { target: { value: '2027-11-07T01:30' } });
    await userEvent.click(firstSave());
    expect(await screen.findByRole('link', { name: /Which time: Choose which of the two times/ })).toBeInTheDocument();
    expect(saved).toHaveLength(0);
  });
});
