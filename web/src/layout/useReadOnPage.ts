import { useEffect, useRef } from 'react';
import { useQuery, useQueryClient, type QueryKey, type UseQueryOptions } from '@tanstack/react-query';
import { useRouterState } from '@tanstack/react-router';

/**
 * What the shell shows on every page (a count in the menu, a banner), read when the app opens, and when the user moves to
 * another page or comes back to the window once it is older than the query's `staleTime`: never on a timer, since the
 * screens do not poll for an idle user.
 */
export function useReadOnPage<T, K extends QueryKey>(query: UseQueryOptions<T, Error, T, K>): T | undefined {
  const queryClient = useQueryClient();
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  const { data } = useQuery(query);
  const last = useRef(pathname);
  useEffect(() => {
    if (last.current === pathname) return;
    last.current = pathname;
    void queryClient
      .fetchQuery(query as Parameters<typeof queryClient.fetchQuery<T, Error, T, K>>[0])
      .catch(() => undefined);
  }, [pathname, queryClient, query]);
  return data;
}
