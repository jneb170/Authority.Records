// The signed-in shell's navigation links: Home matches only the root route so another screen does not keep Home
// marked as the current page.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { agencySettingsQuery } from '../api/agency';
import { sessionQuery, signInOptionsQuery, type CurrentUser } from '../auth/session';

vi.mock('../theme/preferences', () => ({
  usePreferences: () => ({ theme: 'system', density: 'standard' }),
  setTheme: vi.fn(),
  setDensity: vi.fn(),
}));

const { AppShell } = await import('./AppShell');

function mountAt(initialPath: string, permissions: string[] = ['records.read', 'name.read']) {
  const root = createRootRoute({
    component: () => (
      <AppShell>
        <Outlet />
      </AppShell>
    ),
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <h1>Home</h1> });
  const names = createRoute({ getParentRoute: () => root, path: '/names', component: () => <h1>Names</h1> });
  const router = createRouter({
    routeTree: root.addChildren([home, names]),
    basepath: '/app',
    history: createMemoryHistory({ initialEntries: [initialPath] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(sessionQuery.queryKey, {
    userId: 'u',
    displayName: 'Demo Visitor',
    email: 'demo@example.com',
    permissions,
    roles: ['Supervisor'],
    isDemoUser: false,
    switchedOffModules: [],
  } as unknown as CurrentUser);
  client.setQueryData(agencySettingsQuery.queryKey, { agencyName: 'Demo PD' } as never);
  client.setQueryData(signInOptionsQuery.queryKey, { demoSignIn: false } as never);
  render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
}

describe('AppShell navigation current-page indicator', () => {
  it('marks Home current on /app/ and clears it on another screen', async () => {
    mountAt('/app/');
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Home' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Names' })).not.toHaveAttribute('aria-current', 'page');
  });

  it('keeps Home marked current when /app/ has query parameters', async () => {
    mountAt('/app/?ref=bookmark');
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Home' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Names' })).not.toHaveAttribute('aria-current', 'page');
  });

  it('marks only the active area current on /app/names, not Home', async () => {
    mountAt('/app/names');
    expect(await screen.findByRole('heading', { level: 1, name: 'Names' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Names' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Home' })).not.toHaveAttribute('aria-current', 'page');
  });
});

describe('AppShell classic-view markers', () => {
  it('marks an entry that opens a classic page, and no entry that stays in this app', async () => {
    mountAt('/app/', ['records.read', 'name.read', 'name.merge']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    const classic = within(nav).getByRole('link', { name: 'Possible duplicate names (classic view)' });
    expect(classic).toHaveAttribute('href', '/names/duplicates');
    expect(classic.querySelector('svg[aria-hidden="true"]:last-child')).not.toBeNull();
    // A screen in this app has no marker.
    expect(within(nav).getByRole('link', { name: 'Names' })).toBeInTheDocument();
    expect(within(nav).queryByRole('link', { name: 'Names (classic view)' })).toBeNull();
  });
});
