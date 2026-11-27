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
import { landingEntry, requireRead } from './areas';

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;

describe('landingEntry', () => {
  it('is the first screen of this app the user can read, in the menu order', () => {
    expect(landingEntry(user('incident.read', 'name.read'))?.to).toBe('/incidents');
    expect(landingEntry(user('name.read', 'location.read'))?.to).toBe('/names');
    expect(landingEntry(user('case.read', 'citation.read'))?.to).toBe('/citations');
  });

  it('skips classic pages and is undefined when no screen here is readable', () => {
    expect(landingEntry(user('case.read', 'admin.picklists'))).toBeUndefined();
    expect(landingEntry(user())).toBeUndefined();
    expect(landingEntry(undefined)).toBeUndefined();
  });
});

describe('requireRead', () => {
  // The shell's routes: a layout with its own not-found view, and an area route that requires a read permission.
  function show(permissions: string[]) {
    const root = createRootRoute({ component: Outlet });
    const layout = createRoute({
      getParentRoute: () => root,
      id: 'layout',
      component: () => (
        <div data-testid="layout">
          <Outlet />
        </div>
      ),
      notFoundComponent: () => (
        <div data-testid="layout">
          <h1>Page not found</h1>
        </div>
      ),
    });
    const area = createRoute({
      getParentRoute: () => layout,
      path: '/things',
      beforeLoad: () => requireRead(user(...permissions), 'thing.read'),
      component: () => <h1>Things</h1>,
    });
    const router = createRouter({
      routeTree: root.addChildren([layout.addChildren([area])]),
      history: createMemoryHistory({ initialEntries: ['/things'] }),
    });
    render(<RouterProvider router={router} />);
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
});
