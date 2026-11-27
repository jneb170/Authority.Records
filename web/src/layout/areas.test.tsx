import { render, screen } from '@testing-library/react';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import type { CurrentUser } from '../auth/session';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { landingEntry, requireRead, type NotFoundData } from './areas';
import { NotFoundScreen } from './NotFoundScreen';

const user = (...permissions: string[]) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules: [] }) as unknown as CurrentUser;

describe('landingEntry', () => {
  it('is the first screen of this app the user can read, in the menu order', () => {
    expect(landingEntry(user('incident.read', 'name.read'))?.to).toBe('/incidents');
    expect(landingEntry(user('name.read', 'location.read'))?.to).toBe('/names');
    expect(landingEntry(user('case.read', 'citation.read'))?.to).toBe('/cases');
  });

  it('skips classic pages and is undefined when no screen here is readable', () => {
    expect(landingEntry(user('citation.read'))).toBeUndefined();
    expect(landingEntry(user())).toBeUndefined();
    expect(landingEntry(undefined)).toBeUndefined();
  });
});

describe('requireRead', () => {
  // The shell's routes: a layout with its own not-found view, and an area route that requires a read permission.
  function show(
    permissions: string[],
    options: { moduleKey?: string; switchedOff?: CurrentUser['switchedOffModules'] } = {},
  ) {
    const root = createRootRoute({ component: Outlet });
    const layout = createRoute({
      getParentRoute: () => root,
      id: 'layout',
      component: () => (
        <div data-testid="layout">
          <Outlet />
        </div>
      ),
      notFoundComponent: ({ data }: { data?: unknown }) => (
        <div data-testid="layout">
          <NotFoundScreen switchedOff={(data as NotFoundData | undefined)?.switchedOff} />
        </div>
      ),
    });
    const area = createRoute({
      getParentRoute: () => layout,
      path: '/things',
      beforeLoad: () =>
        requireRead(
          { ...user(...permissions), switchedOffModules: options.switchedOff ?? [] },
          'thing.read',
          options.moduleKey,
        ),
      component: () => <h1>Things</h1>,
    });
    const router = createRouter({
      routeTree: root.addChildren([layout.addChildren([area])]),
      history: createMemoryHistory({ initialEntries: ['/things'] }),
    });
    render(
      <QueryClientProvider client={new QueryClient()}>
        <RouterProvider router={router} />
      </QueryClientProvider>,
    );
  }

  it('shows the screen to a user who can read it', async () => {
    show(['thing.read']);
    expect(await screen.findByRole('heading', { name: 'Things' })).toBeInTheDocument();
  });

  it('answers "Page not found" inside the layout to a user who cannot, never the screen', async () => {
    show([]);
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(screen.getByTestId('layout')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Things' })).not.toBeInTheDocument();
  });

  const things = { key: 'things', name: 'Things', dependsOn: null, dependsOnName: null };

  it('names a module the agency has switched off, for an area that passes its key', async () => {
    show([], { moduleKey: 'things', switchedOff: [things] });
    expect(await screen.findByRole('heading', { name: 'Things is switched off for this agency' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Page not found' })).not.toBeInTheDocument();
  });

  it('says which module it needs when that one is off', async () => {
    show([], {
      moduleKey: 'things',
      switchedOff: [{ ...things, dependsOn: 'incidents', dependsOnName: 'Incidents' }],
    });
    expect(await screen.findByText(/It needs Incidents, which is switched off/)).toBeInTheDocument();
  });

  it('is "Page not found" when the module is on and the role lacks the permission', async () => {
    show([], { moduleKey: 'things', switchedOff: [{ ...things, key: 'others' }] });
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  });

  it('is "Page not found" for an area that passes no key, even with its module off', async () => {
    show([], { switchedOff: [things] });
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  });
});
