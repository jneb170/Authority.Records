// The plate and VIN search: what is typed goes in a POST body and nowhere else (D21), and a search too short to send
// is said on the field without a request.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';

const searchByPlate = vi.fn();
const searchByVin = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/vehicles">{children}</a>,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['vehicle.read'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  searchByPlate: (...args: unknown[]) => searchByPlate(...args) as unknown,
  searchByVin: (...args: unknown[]) => searchByVin(...args) as unknown,
}));

const { VehicleSearch } = await import('./VehicleSearch');

const page = (items: unknown[]) => ({ items, pageNumber: 1, pageSize: 25, totalCount: items.length });

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <VehicleSearch />
    </QueryClientProvider>,
  );
}

describe('VehicleSearch', () => {
  beforeEach(() => {
    searchByPlate.mockReset();
    searchByVin.mockReset();
  });

  it('refuses a plate with fewer than four known characters on the field, without a request', async () => {
    const u = userEvent.setup();
    show();
    await u.type(screen.getByRole('searchbox', { name: /^Plate/ }), 'AB?{Enter}');
    expect(await screen.findByText(/at least 4 letters and digits/)).toBeInTheDocument();
    expect(searchByPlate).not.toHaveBeenCalled();
  });

  it('sends a plate pattern, with the state typed where the agency has no state list, in the POST', async () => {
    const u = userEvent.setup();
    searchByPlate.mockResolvedValue(page([]));
    show();
    await u.type(screen.getByRole('searchbox', { name: /^Plate/ }), '7hx?2*');
    await u.type(screen.getByRole('textbox', { name: /^Plate state/ }), 'tx');
    await u.click(screen.getByRole('button', { name: 'Search' }));
    await waitFor(() => expect(searchByPlate).toHaveBeenCalledTimes(1));
    expect(searchByPlate.mock.calls[0]?.slice(0, 4)).toEqual(['7hx?2*', 'TX', 1, 25]);
    expect(await screen.findByText('No vehicle has a plate that fits.')).toBeInTheDocument();
    expect(window.location.href).not.toContain('7hx');
  });
});
