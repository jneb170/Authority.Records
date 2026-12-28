// The routes every area hangs its screens from: the root (focus after navigation) and `signedInRoute`, which checks
// the session and wraps screens in the layout. An area's routes.tsx imports `signedInRoute` from here.
import { QueryClient } from '@tanstack/react-query';
import { createRootRouteWithContext, createRoute, notFound, Outlet, redirect } from '@tanstack/react-router';
import { createContext, useContext } from 'react';
import { z } from 'zod';
import { currentReturnPath } from '../auth/returnPath';
import { sessionQuery, signInOptionsQuery } from '../auth/session';
import { AboutDemoScreen } from '../features/auth/AboutDemoScreen';
import { SignInScreen } from '../features/auth/SignInScreen';
import { FeaturesScreen } from '../features/features-page/FeaturesScreen';
import { AppShell } from '../layout/AppShell';
import { NotFoundScreen, RootNotFoundScreen } from '../layout/NotFoundScreen';
import { useFocusOnNavigate } from '../layout/useFocusOnNavigate';

export interface RouterContext {
  queryClient: QueryClient;
}

export const rootRoute = createRootRouteWithContext<RouterContext>()({
  component: Root,
  notFoundComponent: RootNotFoundScreen,
});

/**
 * After each navigation to a new page inside the app, focus moves to the page's h1, as FocusOnNavigate does in Blazor
 * (Routes.razor); not on the first load, where the skip link stays the first Tab stop (useFocusOnNavigate.ts).
 */
function Root() {
  useFocusOnNavigate();
  return <Outlet />;
}

export const signInRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/sign-in',
  validateSearch: z.object({ returnTo: z.string().optional() }),
  component: function SignInRoute() {
    const { returnTo } = signInRoute.useSearch();
    return <SignInScreen returnTo={returnTo} />;
  },
});

/**
 * The public "About this demo" page (roadmap 0.1): no session needed. It says the data is fictional, so it exists only
 * where the demo sign-in is on (the anonymous GET /api/v1/auth/options); anywhere else the address is not found.
 */
export const aboutRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/about',
  beforeLoad: demoOnly,
  component: AboutDemoScreen,
});

/** The public features page: what the app does, shown with the demo's records, so it too exists only beside the demo. */
export const featuresRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/features',
  beforeLoad: demoOnly,
  component: FeaturesScreen,
});

async function demoOnly({ context }: { context: RouterContext }) {
  const options = await context.queryClient.ensureQueryData(signInOptionsQuery);
  if (!options.demoSignIn) throw notFound();
}

/** Every signed-in screen: the session is checked first, and the layout wraps the screen. */
export const signedInRoute = createRoute({
  getParentRoute: () => rootRoute,
  id: 'signed-in',
  beforeLoad: async ({ context }) => {
    const user = await context.queryClient.ensureQueryData(sessionQuery);
    if (!user) throw redirect({ to: '/sign-in', search: { returnTo: currentReturnPath() } });
    return { user };
  },
  component: () => (
    <InsideShell.Provider value>
      <AppShell>
        <Outlet />
      </AppShell>
    </InsideShell.Provider>
  ),
  notFoundComponent: SignedInNotFound,
});

/** Set inside the signed-in layout, so a not-found view rendered there does not add a second layout. */
const InsideShell = createContext(false);

/**
 * "Page not found" for the signed-in routes, in the layout exactly once. The router shows it in two ways: in place of
 * the layout, when a route's `beforeLoad` throws `notFound()` (requireRead, layout/areas.ts); and inside the layout's
 * Outlet, for an address that starts like a screen's but matches none (`/app/incidents/{id}/x`).
 */
function SignedInNotFound({ data }: { data?: unknown }) {
  if (useContext(InsideShell)) return <NotFoundScreen data={data} />;
  return (
    <AppShell>
      <NotFoundScreen data={data} />
    </AppShell>
  );
}
