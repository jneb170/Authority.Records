// What the home page reads (Documents/specs/web-home.md): the review queues and the user's own recent work. Each read is made only
// for a user whose role the route admits, so no one is sent a refusal; the server still decides who sees which record.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type ReviewQueueItem = components['schemas']['ReviewQueueItemDto'];
export type ArrestReviewQueueItem = components['schemas']['ArrestReviewQueueItemDto'];
export type ReopenRequestQueueItem = components['schemas']['ReopenRequestQueueItemDto'];
export type SupplementQueueItem = components['schemas']['SupplementQueueItemDto'];
export type SupplementToFinish = components['schemas']['SupplementToFinishDto'];

/** Rows a review queue shows on the home page, as the classic ReviewQueuesSection (its total is shown beside it). */
export const queueRows = 10;

export const homeKeys = {
  awaiting: ['incidents', 'reviews', 'awaiting', 'home'] as const,
  returned: ['incidents', 'reviews', 'returned', 'home'] as const,
  supplementsAwaiting: ['incidents', 'reviews', 'supplements', 'awaiting', 'home'] as const,
  supplementsToFinish: ['incidents', 'reviews', 'supplements', 'to-finish', 'home'] as const,
  arrestsAwaiting: ['arrests', 'reviews', 'awaiting', 'home'] as const,
  arrestsReturned: ['arrests', 'reviews', 'returned', 'home'] as const,
  reopenRequests: ['incidents', 'reopen-requests', 'awaiting', 'home'] as const,
};

// Each queue is read again whenever the home page is shown (refetchOnMount 'always'): Back from a report just approved,
// returned or resubmitted must not list it still for the cache's stale time.

/** Reports waiting for review that this user may decide, oldest first (incident.approve). */
export const awaitingReviewQuery = queryOptions({
  queryKey: homeKeys.awaiting,
  refetchOnMount: 'always',
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/reviews/awaiting', { signal, params: { query: { Page: 1, PageSize: queueRows } } }),
    ),
});

/**
 * Supplements waiting for review that this user may decide, oldest first (incident.approve; roadmap 1.1 PR 6): never one
 * they wrote, changed or submitted unless the agency allows self-approval. Decided on the case screen, where they are
 * read. The classic home listed them; this list replaced it when the classic home went (classic retirement A1b).
 */
export const awaitingSupplementReviewQuery = queryOptions({
  queryKey: homeKeys.supplementsAwaiting,
  refetchOnMount: 'always',
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/reviews/supplements/awaiting', {
        signal,
        params: { query: { Page: 1, PageSize: queueRows } },
      }),
    ),
});

/**
 * The supplements this user still owes, oldest first (records.write; post-MVP item 3, PR 2): written by them while the
 * agency reviews supplements and not yet submitted, or returned to them (as writer or as the submitter of the returned
 * round) with what to fix. Each opens its report, whose narratives carry the supplement's review.
 */
export const supplementsToFinishQuery = queryOptions({
  queryKey: homeKeys.supplementsToFinish,
  refetchOnMount: 'always',
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/reviews/supplements/to-finish', {
        signal,
        params: { query: { Page: 1, PageSize: queueRows } },
      }),
    ),
});

/** Reports returned to this user (as creator or last submitter), newest return first (incident.write). */
export const returnedToMeQuery = queryOptions({
  queryKey: homeKeys.returned,
  refetchOnMount: 'always',
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/reviews/returned', { signal, params: { query: { Page: 1, PageSize: queueRows } } }),
    ),
});

/**
 * Arrest reports waiting for review that this user may decide, oldest first (arrest.approve; roadmap 1.1 PR 7). Empty
 * unless the agency reviews arrest reports.
 */
export const awaitingArrestReviewQuery = queryOptions({
  queryKey: homeKeys.arrestsAwaiting,
  refetchOnMount: 'always',
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/arrests/reviews/awaiting', { signal, params: { query: { Page: 1, PageSize: queueRows } } }),
    ),
});

/**
 * Arrest reports returned to this user (as creator or submitter of the returned round), newest return first, with the
 * reviewer's comments (arrest.write; #499). Empty unless the agency reviews arrest reports. The server gives each row's
 * comments only to the author it was returned to.
 */
export const arrestsReturnedToMeQuery = queryOptions({
  queryKey: homeKeys.arrestsReturned,
  refetchOnMount: 'always',
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/arrests/reviews/returned', { signal, params: { query: { Page: 1, PageSize: queueRows } } }),
    ),
});

/** Requests to reopen a closed incident report that this user may decide, oldest first (incident.reopen, 1.1 PR 8). */
export const awaitingReopenRequestsQuery = queryOptions({
  queryKey: homeKeys.reopenRequests,
  refetchOnMount: 'always',
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/reopen-requests/awaiting', {
        signal,
        params: { query: { Page: 1, PageSize: queueRows } },
      }),
    ),
});

export type MyRecentWork = components['schemas']['MyRecentWorkDto'];
export type MyWorkItem = components['schemas']['MyWorkItemDto'];

/**
 * The signed-in user's own work (records.read): their drafts and the reports returned to them, and the other records
 * they created or last changed, at most ten rows a section. The server reads only their own work, each record type only
 * for its read permission, and audits the read as a list naming exactly the rows it returns: the rows shown here.
 * Read again whenever home is shown, as the queues are, so Back from a draft just finished does not list it still.
 */
export const myRecentWorkQuery = queryOptions({
  queryKey: ['me', 'recent-work', 'home'] as const,
  refetchOnMount: 'always',
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/recent-work', { signal })),
});

export type MyLocks = components['schemas']['MyLocksDto'];
export type MyLock = components['schemas']['MyLockDto'];

/**
 * The record locks the signed-in user holds now (records.read), the oldest first: the user's own, in their agency,
 * never a colleague's. The server audits the read as a list naming exactly the rows it returns. Read again whenever
 * home is shown, so a lock released on a record's page is not listed still.
 */
export const myLocksQuery = queryOptions({
  queryKey: ['me', 'locks', 'home'] as const,
  refetchOnMount: 'always',
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/locks', { signal })),
});

/**
 * Lets go of a lock through the record's own release route, which refuses a lock the user does not hold (the server
 * decides; nothing here checks ownership). One typed call per record type the list can hold.
 */
export function releaseMyLock(lock: Pick<MyLock, 'recordType' | 'recordId'>): Promise<unknown> {
  const init = { params: { path: { id: lock.recordId } } };
  switch (lock.recordType) {
    case 'Incident':
      return unwrap(() => api.DELETE('/api/v1/incidents/{id}/lock', init));
    case 'Arrest':
      return unwrap(() => api.DELETE('/api/v1/arrests/{id}/lock', init));
    case 'Citation':
      return unwrap(() => api.DELETE('/api/v1/citations/{id}/lock', init));
    case 'Name':
      return unwrap(() => api.DELETE('/api/v1/names/{id}/lock', init));
    case 'Location':
      return unwrap(() => api.DELETE('/api/v1/locations/{id}/lock', init));
    case 'Narrative':
      return unwrap(() => api.DELETE('/api/v1/narratives/{id}/lock', init));
    case 'PropertyItem':
      return unwrap(() => api.DELETE('/api/v1/property/{id}/lock', init));
    case 'Vehicle':
      return unwrap(() => api.DELETE('/api/v1/vehicles/{id}/lock', init));
    case 'ProtectionOrder':
      return unwrap(() => api.DELETE('/api/v1/protection-orders/{id}/lock', init));
    case 'Warrant':
      return unwrap(() => api.DELETE('/api/v1/warrants/{id}/lock', init));
    case 'FieldContact':
      return unwrap(() => api.DELETE('/api/v1/field-contacts/{id}/lock', init));
    default:
      return Promise.reject(new Error(`No release route for ${lock.recordType}`));
  }
}
