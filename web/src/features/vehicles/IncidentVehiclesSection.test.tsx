// The incident's Vehicles panel with the session and the API replaced: each entry shows the report's copy and facts, a
// pseudonym victim's name stays withheld, the stolen or recovered vehicles are said withheld without property.read
// (never shown as none), the report's state decides what is offered, and taking a vehicle off asks first.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { AgencySettings } from '../../api/agency';
import type { components } from '../../api/schema.gen';
import type { ReportVehicle } from './api';

const user = {
  userId: 'me',
  permissions: ['vehicle.read', 'records.write', 'picklist.read', 'name.read'],
};
const unlinkVehicle = vi.fn();
let answer: { vehicles: ReportVehicle[]; propertyVehicles: unknown } = { vehicles: [], propertyVehicles: null };

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/vehicles">{children}</a>,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentVehiclesQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'vehicles'],
    queryFn: () => Promise.resolve(answer),
  }),
  unlinkVehicle: (...args: unknown[]) => unlinkVehicle(...args) as unknown,
}));

const { IncidentVehiclesSection } = await import('./IncidentVehiclesSection');

const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as AgencySettings;
const incident = (status: string) =>
  ({
    id: 'inc-1',
    status,
    isDeleted: false,
    isVoided: false,
    reviewStatus: null,
    occurredOn: null,
    occurredOnTimeZoneId: null,
  }) as unknown as components['schemas']['IncidentDto'];

const entry = {
  involvementId: 'inv-1',
  vehicleId: 'veh-1',
  vehicleRecordNumber: 4,
  vehicleNumber: 2,
  roleId: 'r1',
  roleValue: 'SUSPECT',
  roleLabel: 'Suspect vehicle',
  sequenceNumber: 1,
  involvedOn: '2026-11-20T00:00:00',
  vinState: 'Known',
  vin: '1HGCM82633A004352',
  vinWarnings: [],
  modelYear: 2003,
  makeCode: 'HOND',
  makeLabel: 'Honda',
  modelCode: null,
  model: 'Accord',
  styleCode: null,
  styleLabel: null,
  primaryColorCode: 'BLU',
  primaryColorLabel: 'Blue',
  secondaryColorCode: null,
  secondaryColorLabel: null,
  vehicleTypeCode: null,
  vehicleTypeLabel: null,
  ownerAppliedNumberAsMarked: null,
  features: null,
  plateId: 'p1',
  plateNumber: 'ABC1234',
  plateStateCode: 'TX',
  plateExpiryYear: null,
  plateIsNonExpiring: false,
  plateTypeCode: null,
  driverNameId: null,
  driverWithheld: true,
  driverPseudonym: 'Jane Roe',
  ownerNameId: null,
  ownerWithheld: false,
  ownerPseudonym: null,
  isCommercial: true,
  carriesHazardousMaterial: false,
  damage: 'Front bumper',
  remarks: null,
  textWithheld: false,
  copiedAtUtc: null,
} as unknown as ReportVehicle;

function show(status = 'Open') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <h2 id="sec-vehicles">Vehicles</h2>
      <IncidentVehiclesSection incident={incident(status)} settings={settings} headingId="sec-vehicles" />
    </QueryClientProvider>,
  );
}

describe('IncidentVehiclesSection', () => {
  beforeEach(() => {
    answer = { vehicles: [entry], propertyVehicles: null };
    user.permissions = ['vehicle.read', 'records.write', 'picklist.read', 'name.read'];
    unlinkVehicle.mockReset();
  });

  it('shows the report’s copy and facts, keeps a pseudonym victim withheld, and passes axe', async () => {
    const { container } = show();
    const card = (await screen.findByRole('heading', { name: 'Vehicle 2: 2003 Honda Accord' })).closest('li');
    if (!card) throw new Error('No entry card');
    expect(within(card).getByText('Suspect vehicle')).toBeInTheDocument();
    expect(within(card).getByText('ABC1234 (TX)')).toBeInTheDocument();
    expect(within(card).getByText('Jane Roe (pseudonym)')).toBeInTheDocument();
    expect(within(card).getByText('Commercial vehicle')).toBeInTheDocument();
    expect(within(card).getByText('Front bumper')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says the stolen or recovered vehicles are withheld without property.read, and offers no property step', async () => {
    show();
    expect(await screen.findByText(/Stolen or recovered vehicles are withheld/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add a vehicle' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a stolen or recovered vehicle' })).not.toBeInTheDocument();
  });

  it('offers no refresh on a closed report and nothing on an archived one but a recovery as property', async () => {
    const { unmount } = show('Closed');
    await screen.findByRole('heading', { name: /Vehicle 2/ });
    expect(screen.queryByRole('button', { name: /Refresh/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Take off the report' })).toBeInTheDocument();
    unmount();
    user.permissions = [...user.permissions, 'property.read', 'property.write'];
    show('Archived');
    await screen.findByRole('heading', { name: /Vehicle 2/ });
    expect(screen.queryByRole('button', { name: 'Take off the report' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a vehicle' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add a stolen or recovered vehicle' })).toBeInTheDocument();
  });

  it('takes a vehicle off the report only once the user confirms', async () => {
    const u = userEvent.setup();
    unlinkVehicle.mockResolvedValue(undefined);
    show();
    await u.click(await screen.findByRole('button', { name: 'Take off the report' }));
    expect(unlinkVehicle).not.toHaveBeenCalled();
    await u.click(screen.getByRole('button', { name: 'Take off' }));
    await waitFor(() => expect(unlinkVehicle).toHaveBeenCalledWith('inc-1', 'inv-1'));
    expect(await screen.findByText('Vehicle 2 taken off the report as Suspect vehicle.')).toBeInTheDocument();
  });
});
