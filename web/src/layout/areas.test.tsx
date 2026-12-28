import { render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import type { CurrentUser } from '../auth/session';
import {
  homeBeforeLoad,
  homeRedirect,
  landingEntry,
  requireAnyOf,
  requireRead,
  superPagesHome,
  switchedOffSentence,
  type SwitchedOffModule,
} from './areas';
import { NotFoundScreen } from './NotFoundScreen';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;

describe('homeRedirect', () => {
  it('keeps a role with records.read on the home page, and sends any other to its first screen, never to /', () => {
    expect(homeRedirect(user('records.read', 'incident.read'))).toBeUndefined();
    expect(landingEntry(user('records.read', 'incident.read'))?.to).toBe('/');
    expect(homeRedirect(user('incident.read', 'name.read'))).toBe('/incidents');
    expect(homeRedirect(user('admin.config'))).toBeUndefined();
    // The Picklists screen (classic retirement B5) is the first React screen the administrator of picklists can read,
    // ahead of the narrative templates (2.4) in the Administration section.
    expect(homeRedirect(user('admin.picklists'))).toBe('/admin/picklists');
    expect(homeRedirect(undefined)).toBeUndefined();
  });
});

describe('homeBeforeLoad', () => {
  // The home route as router.tsx declares it, under the app's base path, and one screen to land on in this app.
  function openHome(signedIn: CurrentUser) {
    const root = createRootRoute({ component: Outlet });
    const home = createRoute({
      getParentRoute: () => root,
      path: '/',
      beforeLoad: () => homeBeforeLoad(signedIn),
      component: () => <h1>Home</h1>,
    });
    const incidents = createRoute({
      getParentRoute: () => root,
      path: '/incidents',
      component: () => <h1>Incidents</h1>,
    });
    const router = createRouter({
      routeTree: root.addChildren([home, incidents]),
      basepath: '/app',
      history: createMemoryHistory({ initialEntries: ['/app/'] }),
    });
    render(<RouterProvider router={router} />);
    return router;
  }

  // A full page load is the browser's: the test stands in for it, and the router's own navigation never runs.
  const replace = vi.fn();
  const assign = vi.fn();
  beforeEach(() => {
    replace.mockClear();
    assign.mockClear();
    vi.stubGlobal('location', { ...window.location, replace, assign, origin: window.location.origin });
  });
  afterEach(() => vi.unstubAllGlobals());

  // The Super role's permissions (RolePermissions.IsGrantedInJurisdiction): no screen of this app.
  const superUser = { ...user('super.jurisdictions', 'super.audit-read'), roles: ['Super'] } as CurrentUser;

  it('sends a holder of super.jurisdictions with no screen here to the Super pages, replacing /app in the history', async () => {
    openHome(superUser);
    await waitFor(() => expect(replace).toHaveBeenCalledWith(superPagesHome));
    expect(superPagesHome).toBe('/super/jurisdictions');
    expect(assign).not.toHaveBeenCalled();
    expect(screen.queryByRole('heading', { name: 'Home' })).toBeNull();
  });

  it('keeps a holder of super.jurisdictions who has a screen here in this app', async () => {
    const withAScreen = openHome({ ...superUser, permissions: [...superUser.permissions, 'incident.read'] });
    expect(await screen.findByRole('heading', { level: 1, name: 'Incidents' })).toBeInTheDocument();
    expect(withAScreen.state.location.pathname).toBe('/incidents');
    expect(replace).not.toHaveBeenCalled();
  });

  it('keeps a holder of super.jurisdictions and records.read on the home page', async () => {
    openHome({ ...superUser, permissions: [...superUser.permissions, 'records.read'] });
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(replace).not.toHaveBeenCalled();
  });

  it('keeps anyone else with no screen here on the page that points to the menu', async () => {
    openHome({ ...user('admin.config'), roles: ['Clerk'] } as CurrentUser);
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    expect(replace).not.toHaveBeenCalled();
    expect(assign).not.toHaveBeenCalled();
  });
});

describe('landingEntry', () => {
  it('is the first screen of this app the user can read, in the menu order', () => {
    expect(landingEntry(user('incident.read', 'name.read'))?.to).toBe('/incidents');
    expect(landingEntry(user('name.read', 'location.read'))?.to).toBe('/names');
    expect(landingEntry(user('case.read', 'incident.read', 'citation.read'))?.to).toBe('/incidents');
    // Cases need incident.read as well (a case shows its incident): without it the menu skips them.
    expect(landingEntry(user('case.read', 'citation.read'))?.to).toBe('/citations');
    // An entry with an andAnyOf rule needs both groups: nibrs.report alone skips the work queue (it needs a record read)
    // and lands on the submissions, which need none.
    expect(landingEntry(user('nibrs.report'))?.to).toBe('/nibrs/submissions');
    expect(landingEntry(user('nibrs.report', 'arrest.read'))?.to).toBe('/arrests');
  });

  it('skips classic pages and is undefined when no screen here is readable', () => {
    expect(landingEntry(user('admin.config'))).toBeUndefined();
    // My settings is everybody's and nobody's place to start a day (roadmap 3.11 PR 9a).
    expect(landingEntry(user('config.read'))).toBeUndefined();
    // Super still lands on its classic pages: the Installation notice screen is opened now and then (neverLanding).
    expect(landingEntry(user('super.jurisdictions', 'super.audit-read'))).toBeUndefined();
    expect(landingEntry(user())).toBeUndefined();
    expect(landingEntry(undefined)).toBeUndefined();
  });
});

describe('requireRead', () => {
  // The shell's routes: a layout with its own not-found view, and an area route that requires a read permission.
  function show(permissions: string[], switchedOffModules: SwitchedOffModule[] = []) {
    const root = createRootRoute({ component: Outlet });
    const layout = createRoute({
      getParentRoute: () => root,
      id: 'layout',
      component: () => (
        <div data-testid="layout">
          <Outlet />
        </div>
      ),
      notFoundComponent: ({ data }) => (
        <div data-testid="layout">
          <NotFoundScreen data={data} />
        </div>
      ),
    });
    const area = createRoute({
      getParentRoute: () => layout,
      path: '/things',
      beforeLoad: () =>
        requireRead({ ...user(...permissions), switchedOffModules } as CurrentUser, 'thing.read', 'things'),
      component: () => <h1>Things</h1>,
    });
    const router = createRouter({
      routeTree: root.addChildren([layout.addChildren([area])]),
      history: createMemoryHistory({ initialEntries: ['/things'] }),
    });
    const client = new QueryClient();
    client.setQueryData(['session'], user(...permissions));
    render(
      <QueryClientProvider client={client}>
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

  it('points a user with no screen here at the menu, never at the site root, which only redirects back (A1b)', async () => {
    show([]);
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(screen.getByText('Open the area you need from the menu.')).toBeInTheDocument();
    expect(screen.queryAllByRole('link')).toEqual([]);
  });
});

describe('requireAnyOf', () => {
  it('lets in a user holding any one of the permissions, and nobody when none is listed', () => {
    expect(() => requireAnyOf(user('admin.users'), ['admin.org', 'admin.users'])).not.toThrow();
    expect(() => requireAnyOf(user('admin.org'), ['admin.org'])).not.toThrow();
    expect(() => requireAnyOf(user('audit.read'), ['admin.org', 'admin.users'])).toThrow();
    expect(() => requireAnyOf(user('admin.org'), [])).toThrow();
    expect(() => requireAnyOf(undefined, ['admin.org'])).toThrow();
  });

  it('lands a holder of admin.org alone on the units screen (1.3R PR 2), the first screen they can read', () => {
    expect(homeRedirect(user('admin.org'))).toBe('/admin/units');
  });
});

describe('a switched-off module', () => {
  const things: SwitchedOffModule = { key: 'things', name: 'Things', dependsOn: null, dependsOnName: null };

  function showOff(module: SwitchedOffModule) {
    const root = createRootRoute({ component: Outlet });
    const area = createRoute({
      getParentRoute: () => root,
      path: '/things',
      beforeLoad: () =>
        requireRead({ ...user(), switchedOffModules: [module] } as CurrentUser, 'thing.read', module.key),
      component: () => <h1>Things</h1>,
    });
    root.update({ notFoundComponent: ({ data }) => <NotFoundScreen data={data} /> });
    const router = createRouter({
      routeTree: root.addChildren([area]),
      history: createMemoryHistory({ initialEntries: ['/things'] }),
    });
    render(
      <QueryClientProvider client={new QueryClient()}>
        <RouterProvider router={router} />
      </QueryClientProvider>,
    );
  }

  it('is named on the page instead of "Page not found"', async () => {
    showOff(things);
    expect(await screen.findByRole('heading', { name: 'Things is switched off' })).toBeInTheDocument();
    expect(screen.getByText('Things is switched off for this agency.')).toBeInTheDocument();
    expect(document.title).toBe('Things is switched off — Authority Records');
  });

  it('says on the page which module it needs, when that is the cause', async () => {
    showOff({ key: 'things', name: 'Things', dependsOn: 'incidents', dependsOnName: 'Incidents' });
    expect(await screen.findByRole('heading', { name: 'Things is switched off' })).toBeInTheDocument();
    expect(
      screen.getByText('Things is switched off for this agency, because it needs Incidents, which is switched off.'),
    ).toBeInTheDocument();
  });

  it('names the module it needs when that is the cause', () => {
    expect(
      switchedOffSentence({ key: 'cases', name: 'Cases', dependsOn: 'incidents', dependsOnName: 'Incidents' }),
    ).toBe('Cases is switched off for this agency, because it needs Incidents, which is switched off.');
  });
});
