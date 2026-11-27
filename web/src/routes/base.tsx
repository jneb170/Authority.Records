// The routes every area hangs its screens from: the root (focus after navigation) and `signedInRoute`, which checks
// the session and wraps screens in the layout. An area's routes.tsx imports `signedInRoute` from here.
import { QueryClient } from '@tanstack/react-query';
import { createRootRouteWithContext, createRoute, Outlet, redirect, useRouterState } from '@tanstack/react-router';
import { createContext, useContext, useEffect, useRef } from 'react';
import { z } from 'zod';
import { currentReturnPath } from '../auth/returnPath';
import { sessionQuery } from '../auth/session';
import { SignInScreen } from '../features/auth/SignInScreen';
import { AppShell } from '../layout/AppShell';
import { NotFoundScreen, RootNotFoundScreen } from '../layout/NotFoundScreen';
import { requestHeadingFocus } from '../layout/focusHeading';

export interface RouterContext {
  queryClient: QueryClient;
}

export const rootRoute = createRootRouteWithContext<RouterContext>()({
  component: Root,
  notFoundComponent: RootNotFoundScreen,
});

function Root() {
  useFocusOnNavigate();
  return <Outlet />;
}

/**
 * After each navigation inside the app, focus moves to the page's h1, as FocusOnNavigate does in Blazor
 * (Routes.razor). Not on the first load: there the skip link stays the first Tab stop and a screen reader starts at
 * the top of the page.
 */
function useFocusOnNavigate() {
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  const loading = useRouterState({ select: (s) => s.status === 'pending' });
  const first = useRef<string | undefined>(undefined);
  useEffect(() => {
    if (loading) return;
    if (first.current === undefined) {
      first.current = pathname;
      return;
    }
    const timer = window.setTimeout(requestHeadingFocus, 0);
    return () => window.clearTimeout(timer);
  }, [pathname, loading]);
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
function SignedInNotFound() {
  if (useContext(InsideShell)) return <NotFoundScreen />;
  return (
    <AppShell>
      <NotFoundScreen />
    </AppShell>
  );
}
