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
import { sessionQuery } from './auth/session';
import { sessionEvents } from './auth/sessionEvents';
import { createAppRouter } from './router';
import { applyPreferences } from './theme/preferences';
applyPreferences();

// After a deploy an open tab may ask for a chunk that no longer exists: load the new version once.
window.addEventListener('vite:preloadError', () => {
  if (!sessionStorage.getItem('ar.reloaded')) {
    sessionStorage.setItem('ar.reloaded', '1');
    window.location.reload();
  }
});

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      // No polling and no refetch while a tab is hidden: an idle screen must not keep the session alive.
      refetchOnWindowFocus: true,
      refetchOnReconnect: true,
      refetchIntervalInBackground: false,
      retry: (count, error) => !(error instanceof ApiProblem && error.status < 500) && count < 2,
      staleTime: 15_000,
    },
  },
});

const router = createAppRouter(queryClient);

sessionEvents.connect({
  onSignedOut: () => {
    // Nothing one user loaded may stay on screen or in memory for the next.
    queryClient.clear();
    queryClient.setQueryData(sessionQuery.queryKey, null);
    void router.navigate({ to: '/sign-in', search: { returnTo: window.location.pathname + window.location.search } });
  },
  onSignedInElsewhere: () => {
    queryClient.clear();
    void router.invalidate();
  },
});

// A page restored from the back/forward cache may show records from before a sign-out: clear and re-check.
window.addEventListener('pageshow', (event) => {
  if (event.persisted) {
    queryClient.clear();
    void router.invalidate();
  }
});

const container = document.getElementById('root');
if (!container) throw new Error('No #root element');
createRoot(container).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <AriaRouterProvider
        navigate={(to) => void router.navigate({ href: to.replace(/^\/app/, '') })}
        useHref={(href) => href}
      >
        <RouterProvider router={router} />
      </AriaRouterProvider>
    </QueryClientProvider>
  </StrictMode>,
);
