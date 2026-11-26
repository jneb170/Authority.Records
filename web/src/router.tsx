// The route tree. Code-based: each area exports its routes from features/<area>/routes.tsx and is added on one line
// below, so tracks never edit the same route file. Every route under `signedInRoute` (routes/base.tsx) requires a
// session; the sign-in route is the only public one. The app is served at /app (WebAppEndpoints.cs).
import { QueryClient } from '@tanstack/react-query';
import { createRoute, createRouter, redirect } from '@tanstack/react-router';
import { arrestRoutes } from './features/arrests/routes';
import { incidentRoutes } from './features/incidents/routes';
import { locationRoutes } from './features/locations/routes';
import { nameRoutes } from './features/names/routes';
import { rootRoute, signInRoute, signedInRoute } from './routes/base';

const homeRoute = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/',
  beforeLoad: () => {
    throw redirect({ to: '/incidents', search: {} });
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
