// The route tree. Code-based: each area exports its routes from features/<area>/routes.tsx and is added on one line
// below, so tracks never edit the same route file. Every route under `signedInRoute` (routes/base.tsx) requires a
// session; the sign-in route is the only public one. The app is served at /app (WebAppEndpoints.cs).
import { QueryClient } from '@tanstack/react-query';
import { createRoute, createRouter, redirect } from '@tanstack/react-router';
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
  // The first screen the user can read (layout/areas.ts); none, a page pointing to the classic app.
  beforeLoad: ({ context }) => {
    const landing = landingEntry(context.user);
    if (landing) throw redirect({ to: landing.to, search: {} });
  },
  component: NoScreensScreen,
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
