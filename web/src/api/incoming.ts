// How many suggestions of other systems wait for the user (GET /api/v1/suggestions/counts, interface.review; roadmap 1G.0
// PR 8). The menu shows it, so it lives with the shell's reads; the review queue's own reads are in features/incoming.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';

export const incomingKeys = {
  lists: ['incoming', 'list'] as const,
  counts: ['incoming', 'counts'] as const,
  detail: (id: string) => ['incoming', 'detail', id] as const,
};

export const incomingCountsQuery = queryOptions({
  queryKey: incomingKeys.counts,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/suggestions/counts', { signal })),
  staleTime: 60_000,
});
