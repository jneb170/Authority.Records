// What the home page reads, only over routes /api/v1 already has (Documents/specs/web-home.md). Each read is made only
// for a user whose role the route admits, so no one is sent a refusal; the server still decides who sees which record.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type ReviewQueueItem = components['schemas']['ReviewQueueItemDto'];

/** Rows a review queue shows on the home page, as the classic ReviewQueuesSection (its total is shown beside it). */
export const queueRows = 10;

export const homeKeys = {
  awaiting: ['incidents', 'reviews', 'awaiting', 'home'] as const,
  returned: ['incidents', 'reviews', 'returned', 'home'] as const,
  openIncidents: ['incidents', 'list', 'home', 'open-count'] as const,
  citationsNeedingCorrection: ['citations', 'list', 'home', 'correction-count'] as const,
};

/** Reports waiting for review that this user may decide, oldest first (incident.approve). */
export const awaitingReviewQuery = queryOptions({
  queryKey: homeKeys.awaiting,
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/reviews/awaiting', { signal, params: { query: { Page: 1, PageSize: queueRows } } }),
    ),
});

/** Reports returned to this user (as creator or last submitter), newest return first (incident.write). */
export const returnedToMeQuery = queryOptions({
  queryKey: homeKeys.returned,
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/reviews/returned', { signal, params: { query: { Page: 1, PageSize: queueRows } } }),
    ),
});

/**
 * How many of the agency's incidents are Open now, whenever they were created: the incident list's own total for its
 * Open filter, the classic home's "open in total" (GetDashboardCountsHandler counts the same).
 */
export const openIncidentCountQuery = queryOptions({
  queryKey: homeKeys.openIncidents,
  queryFn: async ({ signal }) =>
    (
      await unwrap(() =>
        api.GET('/api/v1/incidents', { signal, params: { query: { Status: 'Open', Page: 1, PageSize: 1 } } }),
      )
    ).page.totalCount,
});

/**
 * Issued citations that lack what a citation must carry, whenever created: the citation list's own total for its
 * "Issued, needs correction" filter, the classic home's "issued need correction".
 */
export const citationsNeedingCorrectionCountQuery = queryOptions({
  queryKey: homeKeys.citationsNeedingCorrection,
  queryFn: async ({ signal }) =>
    (
      await unwrap(() =>
        api.GET('/api/v1/citations', {
          signal,
          params: { query: { IsIssued: true, NeedsCorrection: true, Page: 1, PageSize: 1 } },
        }),
      )
    ).totalCount,
});
