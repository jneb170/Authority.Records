// The location list's CSV export shows only to a holder of records.export and location.read (the server decides the
// rest). The router, the session and the API are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useMatch: () => undefined,
  useRouterState: ({ select }: { select: (s: { status: string; location: { state: object } }) => unknown }) =>
    select({ status: 'idle', location: { state: {} } }),
}));
let permissions = ['location.read'];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  locationListQuery: () => ({
    queryKey: ['locations', 'list'],
    queryFn: () => Promise.resolve({ items: [], pageNumber: 1, pageSize: 50, totalCount: 0 }),
  }),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
}));

const { LocationListScreen } = await import('./LocationListScreen');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <LocationListScreen params={{ sort: 'num', desc: true, page: 1, size: 50 }} />
    </QueryClientProvider>,
  );
}

it('offers the CSV export only with records.export and location.read', async () => {
  permissions = ['location.read'];
  const first = mount();
  await screen.findByRole('heading', { name: 'Locations' });
  expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
  first.unmount();
  permissions = ['records.export'];
  const second = mount();
  await screen.findByRole('heading', { name: 'Locations' });
  expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
  second.unmount();
  permissions = ['location.read', 'records.export'];
  mount();
  expect(await screen.findByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
});
