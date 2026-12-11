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
import { homeRedirect, landingEntry, requireAnyOf, requireRead, switchedOffSentence, type SwitchedOffModule } from './areas';
import { NotFoundScreen } from './NotFoundScreen';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;

describe('homeRedirect', () => {
  it('keeps a role with records.read on the home page, and sends any other to its first screen, never to /', () => {
    expect(homeRedirect(user('records.read', 'incident.read'))).toBeUndefined();
    expect(landingEntry(user('records.read', 'incident.read'))?.to).toBe('/');
    expect(homeRedirect(user('incident.read', 'name.read'))).toBe('/incidents');
    expect(homeRedirect(user('admin.config'))).toBeUndefined();
    // The narrative templates screen (2.4) is a React screen the administrator of picklists can read.
    expect(homeRedirect(user('admin.picklists'))).toBe('/narrative-templates');
    expect(homeRedirect(undefined)).toBeUndefined();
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
