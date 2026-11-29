// Users as the screens may know them: display names only (GET /api/v1/users/display-names, records.read; the
// jurisdiction's users). A screen that names a lock holder or an author asks here rather than copying the query.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';

const sortedIds = (ids: readonly (string | null | undefined)[]) =>
  [...new Set(ids.filter((id): id is string => Boolean(id)))].sort();

/**
 * Users' display names by id, at most 100 at a time. Ids it does not know are left out, so a caller shows its neutral
 * wording for them. `enabled` is false with no ids; the caller adds its own gate (records.read).
 */
export const displayNamesQuery = (ids: readonly (string | null | undefined)[]) => {
  const wanted = sortedIds(ids).slice(0, 100);
  return queryOptions({
    queryKey: ['users', 'display-names', wanted] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/display-names', { signal, params: { query: { ids: wanted } } })),
    enabled: wanted.length > 0,
    staleTime: 5 * 60_000,
  });
};
