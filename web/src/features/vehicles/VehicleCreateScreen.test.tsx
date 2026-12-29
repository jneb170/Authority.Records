// The new-vehicle form with the router, the session and the API replaced: the duplicate check's review sends the
// candidates reviewed and the reason; a VIN the agency blocks offers the existing vehicle and no way past it; a VIN
// warning the server raised asks for the reason on the form.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';

const user = { userId: 'me', permissions: ['vehicle.read', 'vehicle.write', 'picklist.read'] };
const createVehicle = vi.fn();
const navigate = vi.fn(() => Promise.resolve());

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/vehicles">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => navigate,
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
  createVehicle: (...args: unknown[]) => createVehicle(...args) as unknown,
  findVehicleMatches: () => Promise.resolve([]),
}));

const { VehicleCreateScreen } = await import('./VehicleCreateScreen');

const candidate = {
  vehicleId: 'v9',
  recordNumber: 9,
  modelYear: 2003,
  makeCode: 'HOND',
  makeLabel: 'Honda',
  model: 'Accord',
  styleCode: null,
  primaryColorCode: null,
  primaryColorLabel: null,
  vehicleTypeCode: null,
  score: 100,
  strength: 5,
  hasConflicts: false,
  evidence: [{ code: 'VIN', strength: 5, points: 100, description: 'Same VIN' }],
  statusNotices: [],
};
const duplicate = (extra: Record<string, unknown>) =>
  new ApiProblem(409, {
    type: 'about:blank',
    title: 'Possible duplicate vehicle',
    status: 409,
    code: 'vehicle.possible-duplicate',
    detail: 'Check the matches.',
    matches: [candidate],
    blocked: false,
    reasonRequired: false,
    reasonMissing: false,
    ...extra,
  } as never);

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <VehicleCreateScreen />
    </QueryClientProvider>,
  );
}

async function typeVin(u: ReturnType<typeof userEvent.setup>, vin: string) {
  await u.type(await screen.findByRole('textbox', { name: /^VIN as read/ }), vin);
}

describe('VehicleCreateScreen', () => {
  beforeEach(() => {
    createVehicle.mockReset();
    navigate.mockClear();
  });

  it('asks the on-screen keyboard for capitals on the VIN and plate and for digits on the years', async () => {
    show();
    const vin = await screen.findByRole('textbox', { name: /^VIN as read/ });
    for (const field of [vin, screen.getByRole('textbox', { name: /^Plate number/ })]) {
      expect(field).toHaveAttribute('autocapitalize', 'characters');
      expect(field).toHaveAttribute('spellcheck', 'false');
      expect(field).toHaveAttribute('autocorrect', 'off');
    }
    expect(screen.getByRole('textbox', { name: 'Model year' })).toHaveAttribute('inputmode', 'numeric');
    const add = screen.getByRole('button', { name: /^Add vehicle/ }) as HTMLButtonElement;
    expect(screen.getByRole('group', { name: 'Add the vehicle' })).toContainElement(add);
    expect(add.form).toBe((vin as HTMLInputElement).form);
  });

  it('adds past a possible duplicate only once the user confirms the candidates, and sends them with the reason', async () => {
    const u = userEvent.setup();
    show();
    await typeVin(u, '1HGCM82633A004352');
    createVehicle.mockRejectedValueOnce(duplicate({ reasonRequired: true }));
    await u.click(screen.getByRole('button', { name: /^Add vehicle/ }));
    expect(await screen.findByRole('heading', { name: 'Possible duplicate: check before adding' })).toHaveFocus();
    await u.click(screen.getByRole('checkbox', { name: /different vehicle/ }));
    await u.type(screen.getByRole('textbox', { name: /^Why it is a different vehicle/ }), 'A cloned VIN');
    createVehicle.mockResolvedValueOnce({ result: { id: 'new', recordNumber: 10, crossReferences: [] } });
    await u.click(screen.getByRole('button', { name: 'Add as a new vehicle anyway' }));
    await waitFor(() => expect(createVehicle).toHaveBeenCalledTimes(2));
    expect(createVehicle.mock.calls[1]?.[0]).toMatchObject({
      reviewedMatchVehicleIds: ['v9'],
      notDuplicateReason: 'A cloned VIN',
    });
    await waitFor(() => expect(navigate).toHaveBeenCalled());
  });

  it('offers the existing vehicle and no way past it when the agency blocks a second vehicle with the VIN', async () => {
    const u = userEvent.setup();
    show();
    await typeVin(u, '1HGCM82633A004352');
    createVehicle.mockRejectedValueOnce(duplicate({ blocked: true }));
    await u.click(screen.getByRole('button', { name: /^Add vehicle/ }));
    expect(await screen.findByRole('heading', { name: 'This VIN is already in the index' })).toBeInTheDocument();
    expect(screen.getByText(/No\. 9/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /anyway/ })).not.toBeInTheDocument();
  });

  it('asks for the reason when the server raises a VIN warning, and sends it', async () => {
    const u = userEvent.setup();
    show();
    // A VIN the screen's own check accepts; the server still says it raises a warning.
    await typeVin(u, '1HGCM82633A004352');
    createVehicle.mockRejectedValueOnce(
      new ApiProblem(422, {
        type: 'about:blank',
        title: 'Check the VIN',
        status: 422,
        code: 'vehicle.vin-warning',
        warnings: ['CHECK_DIGIT'],
      } as never),
    );
    await u.click(screen.getByRole('button', { name: /^Add vehicle/ }));
    const reason = await screen.findByRole('textbox', { name: /^Why the VIN is right/ });
    await u.type(reason, 'Read twice off the door');
    createVehicle.mockResolvedValueOnce({ result: { id: 'new', recordNumber: 10, crossReferences: [] } });
    await u.click(screen.getByRole('button', { name: /^Add vehicle/ }));
    await waitFor(() => expect(createVehicle).toHaveBeenCalledTimes(2));
    expect(createVehicle.mock.calls[1]?.[0]).toMatchObject({ vinOverrideReason: 'Read twice off the door' });
  });
});
