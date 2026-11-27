// The route tree. Code-based: each area exports its routes from features/<area>/routes.tsx and is added on one line
// below, so tracks never edit the same route file. Every route under `signedInRoute` (routes/base.tsx) requires a
// session; the sign-in route is the only public one. The app is served at /app (WebAppEndpoints.cs).
import { QueryClient } from '@tanstack/react-query';
import { createRoute, createRouter, redirect } from '@tanstack/react-router';
import { Permissions } from './auth/permissions';
import { hasPermission } from './auth/session';
import { HomeScreen } from './features/home/HomeScreen';
import { landingEntry } from './layout/areas';
import { NoScreensScreen } from './layout/NoScreensScreen';
import { agencyRoutes } from './features/agencies/routes';
import { arrestRoutes } from './features/arrests/routes';
import { caseRoutes } from './features/cases/routes';
import { citationRoutes } from './features/citations/routes';
import { incidentRoutes } from './features/incidents/routes';
import { locationRoutes } from './features/locations/routes';
import { nameRoutes } from './features/names/routes';
import { protectionOrderRoutes } from './features/protection-orders/routes';
import { propertyRoutes } from './features/property/routes';
import { rootRoute, signInRoute, signedInRoute } from './routes/base';

const homeRoute = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/',
  // The home page for a role the menu offers it to (records.read, as the classic NavMenu); for any other, the first
  // screen it can read (layout/areas.ts), and none, a page pointing to the classic app. landingEntry never answers
  // with this page for a role without records.read, so this never redirects to itself.
  beforeLoad: ({ context }) => {
    if (hasPermission(context.user, Permissions.recordsRead)) return;
    const landing = landingEntry(context.user);
    if (landing) throw redirect({ to: landing.to, search: {} });
  },
  component: function HomeRoute() {
    const { user } = homeRoute.useRouteContext();
    return hasPermission(user, Permissions.recordsRead) ? <HomeScreen /> : <NoScreensScreen />;
  },
});

const routeTree = rootRoute.addChildren([
  signInRoute,
  signedInRoute.addChildren([
    homeRoute,
    ...incidentRoutes,
    ...locationRoutes,
    ...nameRoutes,
    ...arrestRoutes,
    ...citationRoutes,
    ...propertyRoutes,
    ...agencyRoutes,
    ...caseRoutes,
    ...protectionOrderRoutes,
    // Each area's routes go here, one line each.
  ]),
]);

export function createAppRouter(queryClient: QueryClient) {
  return createRouter({
    routeTree,
    basepath: '/app',
    context: { queryClient },
    defaultPreload: 'intent',
    scrollRestoration: true,
  });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
