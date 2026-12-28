// The queues home counts beside the review queues (Documents/specs/web-home.md, "Waiting for you"): each is the read its
// own screen makes, asked for one row, the one to take first (the first of that screen's list; for calls, the longest waiting). Home shows that row with the queue's total, so
// each read's audit row (a List naming the records on the page) names exactly what the page shows; nothing is counted
// from a list the user never saw. Each is asked only of a user whose permissions its route admits (WorkWaiting.tsx).
//
// Read again whenever home is shown (the two rejected reads excepted, below), so Back from a queue just worked does not show its old count, but not on window
// focus: a tab left open would add a row to the audit log each time its window is clicked.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { queueRows } from './api';

export type CallItem = components['schemas']['CallListItemDto'];
export type NibrsQueueItem = components['schemas']['NibrsWorkQueueItemDto'];
export type NibrsSubmittedItem = components['schemas']['NibrsSubmittedQueueItemDto'];
export type DuplicatePage = components['schemas']['NameDuplicatePageDto'];
export type ReleaseRequestItem = components['schemas']['ReleaseRequestListItemDto'];
export type FieldContactItem = components['schemas']['FieldContactListItemDto'];
export type RecordsCheckItem = components['schemas']['RecordsCheckListItemDto'];

/** Rejected as first sent, or by an error the state passed on after accepting the report. */
type RejectedKind = 'Rejected' | 'RejectedAfterAcceptance';

const whenShown = { refetchOnMount: 'always', refetchOnWindowFocus: false } as const;

const first = { Page: 1, PageSize: 1 } as const;

export const homeWorkKeys = {
  calls: (mine: boolean) => ['calls', 'list', 'home', 'report-needed', mine] as const,
  nibrs: ['nibrs', 'queue', 'home'] as const,
  nibrsRejected: (kind: RejectedKind) => ['nibrs', 'queue-submitted', 'home', kind] as const,
  duplicates: ['names', 'duplicates', 'home'] as const,
  release: ['release', 'list', 'home'] as const,
  fieldContacts: ['field-contacts', 'review-queue', 'home'] as const,
  // Under the lists' own key (recordsCheckKeys.all), so a step taken on a report reads them again.
  recordsToCheck: ['incidents', 'records-check', 'home', 'to-check'] as const,
  recordsSentBack: ['incidents', 'records-check', 'home', 'sent-back'] as const,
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

/**
 * The reports the state rejected (nibrs.report), as the work queue's two rejected tabs list them. For the first, the
 * server builds each rejected report again to say whether it changed since, so an answer is kept five minutes rather than read on every
 * return to home; a change made on the NIBRS screens drops it (their keys start with 'nibrs').
 */
export const nibrsRejectedQuery = (kind: RejectedKind) =>
  queryOptions({
    queryKey: homeWorkKeys.nibrsRejected(kind),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/nibrs/queue/submitted', { signal, params: { query: { Kind: kind, ...first } } })),
    staleTime: 5 * 60_000,
    refetchOnWindowFocus: false,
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

/**
 * Approved reports Records has not checked as they stand (incident.records-check), the oldest approval first. Asked only
 * while the agency has Records check approved reports: the list is not found otherwise.
 */
export const reportsForRecordsQuery = queryOptions({
  queryKey: homeWorkKeys.recordsToCheck,
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/records-check', { signal, params: { query: { List: 'ToCheck', ...first } } }),
    ),
  ...whenShown,
});

/**
 * The reports Records sent back to this person for a correction, each with Records' note (incident.read, and only those
 * their incident.write reaches). The card and the list further down ("Reports needing you") read it once between them.
 */
export const sentBackByRecordsQuery = queryOptions({
  queryKey: homeWorkKeys.recordsSentBack,
  queryFn: ({ signal }) =>
    unwrap(() =>
      api.GET('/api/v1/incidents/records-check/sent-back', {
        signal,
        params: { query: { Page: 1, PageSize: queueRows } },
      }),
    ),
  ...whenShown,
});
