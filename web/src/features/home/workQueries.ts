// The queues home counts beside the review queues (Documents/specs/web-home.md, "Waiting for you"): each is the read its
// own screen makes, asked for one row, the one that screen lists first. Home shows that row with the queue's total, so
// each read's audit row (a List naming the records on the page) names exactly what the page shows; nothing is counted
// from a list the user never saw. Each is asked only of a user whose permissions its route admits (WorkWaiting.tsx).
//
// Read again whenever home is shown, so Back from a queue just worked does not show its old count, but not on window
// focus: a tab left open would add a row to the audit log each time its window is clicked.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type CallItem = components['schemas']['CallListItemDto'];
export type NibrsQueueItem = components['schemas']['NibrsWorkQueueItemDto'];
export type NibrsSubmittedItem = components['schemas']['NibrsSubmittedQueueItemDto'];
export type DuplicatePage = components['schemas']['NameDuplicatePageDto'];
export type ReleaseRequestItem = components['schemas']['ReleaseRequestListItemDto'];
export type FieldContactItem = components['schemas']['FieldContactListItemDto'];

const whenShown = { refetchOnMount: 'always', refetchOnWindowFocus: false } as const;

const first = { Page: 1, PageSize: 1 } as const;

export const homeWorkKeys = {
  calls: (mine: boolean) => ['calls', 'list', 'home', 'report-needed', mine] as const,
  nibrs: ['nibrs', 'queue', 'home'] as const,
  nibrsRejected: ['nibrs', 'queue-submitted', 'home', 'Rejected'] as const,
  duplicates: ['names', 'duplicates', 'home'] as const,
  release: ['release', 'list', 'home'] as const,
  fieldContacts: ['field-contacts', 'review-queue', 'home'] as const,
};

/**
 * The calls dispatch marked as needing a report that have none yet, the longest waiting first (call.read): the user's
 * own calls when `mine`, else the agency's. Read with the POST, as the Calls list is, so nothing typed is in a URL.
 */
export const callsNeedingReportQuery = (mine: boolean) =>
  queryOptions({
    queryKey: homeWorkKeys.calls(mine),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/calls/search', {
          signal,
          body: {
            mine: mine ? true : null,
            reportNeed: 'Needed',
            hasReport: false,
            sort: 'received',
            descending: false,
            page: 1,
            pageSize: 1,
          },
        }),
      ),
    ...whenShown,
  });

/** The NIBRS work queue (nibrs.report): reports the state accepted that changed since or must be deleted, newest change first. */
export const nibrsToFixQuery = queryOptions({
  queryKey: homeWorkKeys.nibrs,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/nibrs/queue', { signal, params: { query: first } })),
  ...whenShown,
});

/** The reports the state rejected (nibrs.report), as the work queue's Rejected tab lists them. */
export const nibrsRejectedQuery = queryOptions({
  queryKey: homeWorkKeys.nibrsRejected,
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/nibrs/queue/submitted', { signal, params: { query: { Kind: 'Rejected', ...first } } }),
    ),
  ...whenShown,
});

/** The possible duplicate names still open (name.merge), the strongest match first. */
export const duplicateNamesQuery = queryOptions({
  queryKey: homeWorkKeys.duplicates,
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/names/duplicates', { signal, params: { query: { Status: 'Open', ...first } } })),
  ...whenShown,
});

/** The records requests not closed (release.read), the earliest date first. */
export const openReleaseRequestsQuery = queryOptions({
  queryKey: homeWorkKeys.release,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/release-requests', { signal, params: { query: first } })),
  ...whenShown,
});

/** The field contacts waiting for this reviewer (fieldcontact.review), the longest waiting first. */
export const fieldContactsToReviewQuery = queryOptions({
  queryKey: homeWorkKeys.fieldContacts,
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/field-contacts/review-queue', { signal, params: { query: { pageNumber: 1, pageSize: 1 } } }),
    ),
  ...whenShown,
});
