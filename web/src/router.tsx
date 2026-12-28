// The route tree. Code-based: each area exports its routes from features/<area>/routes.tsx and is added on one line
// below, so tracks never edit the same route file. Every route under `signedInRoute` (routes/base.tsx) requires a
// session; the sign-in route is the only public one. The app is served at /app (WebAppEndpoints.cs).
import { QueryClient } from '@tanstack/react-query';
import { createRoute, createRouter } from '@tanstack/react-router';
import { Permissions } from './auth/permissions';
import { hasPermission } from './auth/session';
import { HomeScreen } from './features/home/HomeScreen';
import { homeBeforeLoad } from './layout/areas';
import { NoScreensScreen } from './layout/NoScreensScreen';
import { startBeforeLoad } from './layout/startingScreen';
import { adminRoutes } from './features/admin/routes';
import { agencyRoutes } from './features/agencies/routes';
import { installationRoutes } from './features/installation/routes';
import { regionRoutes } from './features/region/routes';
import { mySettingsRoutes } from './features/mySettings/routes';
import { addedFieldRoutes } from './features/added-fields/routes';
import { narrativeTemplateRoutes } from './features/narrative-templates/routes';
import { entryTypeRoutes } from './features/entry-types/routes';
import { picklistRoutes } from './features/picklists/routes';
import { chargeRoutes } from './features/charges/routes';
import { arrestRoutes } from './features/arrests/routes';
import { callRoutes } from './features/calls/routes';
import { caseRoutes } from './features/cases/routes';
import { citationRoutes } from './features/citations/routes';
import { evidenceRoutes } from './features/evidence/routes';
import { incomingRoutes } from './features/incoming/routes';
import { interfaceRoutes } from './features/interfaces/routes';
import { incidentRoutes } from './features/incidents/routes';
import { locationRoutes } from './features/locations/routes';
import { recordNumberRoutes } from './features/record-numbers/routes';
import { nameRoutes } from './features/names/routes';
import { nibrsRoutes } from './features/nibrs/routes';
import { protectionOrderRoutes } from './features/protection-orders/routes';
import { reportRoutes } from './features/reports/routes';
import { analyticsRoutes } from './features/analytics/routes';
import { propertyRoutes } from './features/property/routes';
import { relationshipRoutes } from './features/relationships/routes';
import { vehicleRoutes } from './features/vehicles/routes';
import { releaseRoutes } from './features/release/routes';
import { searchRoutes } from './features/search/routes';
import { userRoutes } from './features/users/routes';
import { geofileRoutes } from './features/geofile/routes';
import { followScreens } from './features/help/cameFrom';
import { helpRoutes } from './features/help/routes';
import { fieldContactRoutes } from './features/field-contacts/routes';
import { warrantRoutes } from './features/warrants/routes';
import { offlineTrialRoute } from './offline/trial/routes';
import { aboutRoute, featuresRoute, rootRoute, signInRoute, signedInRoute } from './routes/base';

const homeRoute = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/',
  // The home page for a role the menu offers it to (records.read, as the classic NavMenu); for any other, the first
  // screen it can read; with none, a Super user goes to the Super pages, as from the site's root, and anyone else gets a
  // page pointing to the menu's classic entries (homeBeforeLoad, layout/areas.ts).
  beforeLoad: ({ context }) => homeBeforeLoad(context.user),
  component: function HomeRoute() {
    const { user } = homeRoute.useRouteContext();
    return hasPermission(user, Permissions.recordsRead) ? <HomeScreen /> : <NoScreensScreen />;
  },
});

// Where signing in and changing agency land when no page was asked for (roadmap 3.11 PR 11): never a page of its own, only the
// way to the user's starting screen.
const startRoute = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/start',
  beforeLoad: ({ context }) => startBeforeLoad(context.queryClient, context.user),
});

const routeTree = rootRoute.addChildren([
  signInRoute,
  aboutRoute,
  featuresRoute,
  offlineTrialRoute,
  signedInRoute.addChildren([
    homeRoute,
    startRoute,
    ...incidentRoutes,
    ...locationRoutes,
    ...recordNumberRoutes,
    ...geofileRoutes,
    ...nameRoutes,
    ...arrestRoutes,
    ...citationRoutes,
    ...propertyRoutes,
    ...evidenceRoutes,
    ...interfaceRoutes,
    ...callRoutes,
    ...incomingRoutes,
    ...relationshipRoutes,
    ...vehicleRoutes,
    ...agencyRoutes,
    ...installationRoutes,
    ...regionRoutes,
    ...mySettingsRoutes,
    ...helpRoutes,
    ...narrativeTemplateRoutes,
    ...entryTypeRoutes,
    ...addedFieldRoutes,
    ...picklistRoutes,
    ...chargeRoutes,
    ...caseRoutes,
    ...protectionOrderRoutes,
    ...warrantRoutes,
    ...fieldContactRoutes,
    ...nibrsRoutes,
    ...reportRoutes,
    ...analyticsRoutes,
    ...releaseRoutes,
    ...adminRoutes,
    ...userRoutes,
    ...searchRoutes,
    // Each area's routes go here, one line each.
  ]),
]);

export function createAppRouter(queryClient: QueryClient) {
  const router = createRouter({
    routeTree,
    basepath: '/app',
    context: { queryClient },
    defaultPreload: 'intent',
    scrollRestoration: true,
  });
  // Help offers first the tasks of the screen the person came from (features/help/cameFrom.ts).
  followScreens(router);
  return router;
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
