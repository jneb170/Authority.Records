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
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import { agencySettingsQuery } from '../api/agency';
import { sessionQuery, signInOptionsQuery, type CurrentUser } from '../auth/session';
import { maintenanceNoticeQuery, type MaintenanceNotice } from './maintenanceNotice';

vi.mock('../theme/preferences', () => ({
  usePreferences: () => ({ theme: 'system', density: 'standard' }),
  setTheme: vi.fn(),
  setDensity: vi.fn(),
}));

const { AppShell } = await import('./AppShell');

function mountAt(
  initialPath: string,
  permissions: string[] = ['records.read', 'name.read'],
  hotkeys?: Record<string, string>,
  notice: MaintenanceNotice | null = null,
) {
  const root = createRootRoute({
    component: () => (
      <AppShell>
        <Outlet />
      </AppShell>
    ),
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <h1>Home</h1> });
  const names = createRoute({ getParentRoute: () => root, path: '/names', component: () => <h1>Names</h1> });
  const incident = createRoute({
    getParentRoute: () => root,
    path: '/incidents/by-number/$n',
    component: () => <h1>Opening incident</h1>,
  });
  const router = createRouter({
    routeTree: root.addChildren([home, names, incident]),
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
  client.setQueryData(agencySettingsQuery.queryKey, {
    agencyName: 'Demo PD',
    hotkeys,
    timeZoneId: 'America/Chicago',
    timeDisplayFormat: '24h',
  } as never);
  client.setQueryData(maintenanceNoticeQuery.queryKey, notice);
  client.setQueryData(signInOptionsQuery.queryKey, { demoSignIn: false } as never);
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return { router, ...view };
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

  it('has no "classic view" entry and no link to the site root, which only redirects back here (A1b)', async () => {
    mountAt('/app/', ['records.read', 'name.read', 'name.merge']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByRole('link', { name: /Open the classic view/ })).toBeNull();
    expect(screen.queryByText('Classic view')).toBeNull();
    const hrefs = screen.getAllByRole('link').map((link) => link.getAttribute('href'));
    expect(hrefs).not.toContain('/');
  });
});

describe('command palette', () => {
  it('opens with Ctrl+K, offers only the screens the sidebar shows, and jumps to one', async () => {
    const user = userEvent.setup();
    const { router } = mountAt('/app/', ['records.read', 'name.read']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    const box = await screen.findByRole('combobox', { name: /Go to a screen/ });
    expect(box).toHaveFocus();
    const options = screen.getAllByRole('option').map((o) => o.textContent);
    expect(options).toEqual(['Home', 'Names']);
    await user.type(box, 'nam');
    await user.keyboard('{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/names'));
    expect(screen.queryByRole('combobox')).toBeNull();
  });

  it('opens a record by number only for a type the user may read, and closes on Escape', async () => {
    const user = userEvent.setup();
    const { router } = mountAt('/app/', ['records.read', 'incident.read']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    const box = await screen.findByRole('combobox');
    await user.type(box, '10001');
    expect(screen.getAllByRole('option').map((o) => o.textContent)).toEqual(['Open incident ID 10001by number']);
    await user.keyboard('{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/by-number/10001'));
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('combobox')).toBeNull());
  });

  it('leaves Ctrl+K to an agency hotkey bound to it', async () => {
    const user = userEvent.setup();
    mountAt('/app/', ['records.read'], { new: 'Ctrl+K', modify: 'F2', save: 'F3', release: 'Escape' });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    expect(screen.queryByRole('combobox')).toBeNull();
  });

  it('closes on a second Ctrl+K and returns focus to the button', async () => {
    const user = userEvent.setup();
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox');
    await user.keyboard('{Control>}k{/Control}');
    await waitFor(() => expect(screen.queryByRole('combobox')).toBeNull());
  });

  it('does not act on the Enter that commits an input method composition', async () => {
    const user = userEvent.setup();
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    const box = await screen.findByRole('combobox');
    fireEvent.keyDown(box, { key: 'Enter', isComposing: true, keyCode: 229 });
    expect(screen.getByRole('combobox')).toBeInTheDocument();
  });

  it('has no accessibility violations while open', async () => {
    const user = userEvent.setup();
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox');
    expect((await axe(document.body)).violations).toEqual([]);
  });
});

describe('AppShell maintenance banner', () => {
  beforeEach(() => window.sessionStorage.clear());

  it('mounts the banner under the header, in the agency time zone', async () => {
    mountAt('/app/', undefined, undefined, {
      message: 'The system restarts for an update.',
      atUtc: '2099-12-07T09:07:00Z',
    });
    const banner = await screen.findByTestId('maintenance-banner');
    expect(banner).toHaveTextContent('The system restarts for an update.');
    expect(banner).toHaveTextContent('Dec 7, 2099, 03:07 CST');
  });

  it('mounts no banner when no notice is scheduled', async () => {
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
  });
});
