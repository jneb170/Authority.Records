// Focus after navigation (Routes.razor's FocusOnNavigate in Blazor): when the page changes, its h1 takes focus
// (focusHeading.ts). Only a new page does: a navigation that stays on the same path (a search refined in the URL, or
// a replace that clears a notice from the history entry's state) leaves focus where it is. And a screen that focuses
// something itself once it lands (a notice) uses `claimFocus`, so the heading does not take it back a moment later.
import { useEffect, useRef } from 'react';
import { useRouterState } from '@tanstack/react-router';
import { focusHeadingAfterNavigation, startNavigation } from './focusHeading';

export function useFocusOnNavigate() {
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  const loading = useRouterState({ select: (s) => s.status === 'pending' });
  // The path focus was last settled for; undefined until the first page, which the browser focuses itself.
  const settled = useRef<string | undefined>(undefined);
  useEffect(() => {
    if (loading) {
      startNavigation();
      return;
    }
    if (settled.current === undefined || settled.current === pathname) {
      settled.current = pathname;
      return;
    }
    settled.current = pathname;
    const timer = window.setTimeout(focusHeadingAfterNavigation, 0);
    return () => window.clearTimeout(timer);
  }, [pathname, loading]);
}
