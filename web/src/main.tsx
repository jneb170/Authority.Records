import './zodConfig';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { RouterProvider } from '@tanstack/react-router';
import { RouterProvider as AriaRouterProvider } from 'react-aria-components';
import './theme/fonts';
import './theme/tokens.css';
import './theme/global.css';
import { ApiProblem } from './api/problems';
import {
  followAgencyChange,
  followAgencyRestored,
  pageRestored,
  retryQuery,
  retryQueryDelay,
} from './auth/activeAgency';
import { sessionQuery } from './auth/session';
import { sessionEvents } from './auth/sessionEvents';
import { lockedNavigationBlocker, sessionLockHolds } from './auth/sessionLock';
import { createAppRouter } from './router';
import { navigateBridge } from './routerBridge';
import { applyPreferences } from './theme/preferences';
applyPreferences();

// After a deploy an open tab may ask for a chunk that no longer exists: load the new version once.
// The flag (sessionStorage, no record data) stops a reload loop if the new version is broken too.
window.addEventListener('vite:preloadError', () => {
  try {
    if (sessionStorage.getItem('ar.reloaded')) return;
    sessionStorage.setItem('ar.reloaded', '1');
  } catch {
    return; // storage blocked: do not risk a loop
  }
  window.location.reload();
});

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      // No polling and no refetch while a tab is hidden: an idle screen must not keep the session alive.
      refetchOnWindowFocus: true,
      // Not on reconnect: a car computer on patchy coverage reconnects often, and refetching then would keep an
      // unattended session alive (CJIS AC-11). Window focus is the user coming back, so it refetches.
      refetchOnReconnect: false,
      refetchIntervalInBackground: false,
      // A read refused because the session moved to another agency waits for the user's choice (auth/activeAgency.ts).
      retry: retryQuery((count, error) => !(error instanceof ApiProblem && error.status < 500) && count < 2),
      retryDelay: retryQueryDelay,
      staleTime: 15_000,
    },
  },
});

const router = createAppRouter(queryClient);
// First, so it decides before any screen's unsaved-changes prompt: no navigation behind the lock screen (roadmap 1.5).
router.history.block(lockedNavigationBlocker);

sessionEvents.connect({
  onSignedOut: () => {
    // Nothing one user loaded may stay on screen or in memory for the next.
    queryClient.clear();
    queryClient.setQueryData(sessionQuery.queryKey, null);
    void router.navigate({ to: '/sign-in', search: { returnTo: window.location.pathname + window.location.search } });
  },
  onUserChanged: () => {
    // A full load drops every query, form value and component state the previous user's session left in memory.
    queryClient.clear();
    window.location.assign('/app/');
  },
  // The session moved to another agency (classic B0, D16, D17): an idle page starts afresh at /app/ (the record on
  // screen belongs to the agency left), and a page that is editing keeps its work and asks (auth/activeAgency.ts).
  onAgencyChanged: (agencyId) => followAgencyChange(queryClient, agencyId),
  onAgencyRestored: () => followAgencyRestored(queryClient),
});

// A page restored from the back/forward cache may show records from before a sign-out: clear and re-check. Not a page
// the idle lock covers, or whose lock time passed while it was away (roadmap 1.5 PR 3b): it keeps its work under the
// cover, and the lock asks the server, which signs it out (clearing the cache) if the session ended, and uncovers it only
// for the same user.
window.addEventListener('pageshow', (event) => {
  if (event.persisted) {
    pageRestored();
    if (sessionLockHolds()) return;
    queryClient.clear();
    void router.invalidate();
  }
});

const container = document.getElementById('root');
if (!container) throw new Error('No #root element');
createRoot(container).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <AriaRouterProvider navigate={navigateBridge(router)} useHref={(href) => href}>
        <RouterProvider router={router} />
      </AriaRouterProvider>
    </QueryClientProvider>
  </StrictMode>,
);
