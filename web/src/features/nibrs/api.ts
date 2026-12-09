// The NIBRS work queue over /api/v1 (GET /nibrs/queue, Modules.Records.UI/Api/NibrsApiEndpoints.cs; roadmap 1.2 PR 9,
// Documents/specs/1.2-nibrs-completion.md, "Work queue"): the agency's reports the state accepted that have changed
// since (resubmit) or need deleting, newest change first. The server lists, and counts, only reports whose record the
// caller may read, and says less about an arrestee to a reader who cannot open every arrest and citation. The re-check
// (POST /nibrs/reports/recheck, roadmap 1.10N, D14) re-evaluates the accepted reports the same queue reaches.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type NibrsQueueItem = components['schemas']['NibrsWorkQueueItemDto'];
export type NibrsQueuePage = components['schemas']['PagedResultOfNibrsWorkQueueItemDto'];
export type NibrsSourceKind = components['schemas']['NibrsReportSourceKind'];
export type NibrsReportType = components['schemas']['NibrsReportType'];
export type NibrsRecheckResult = components['schemas']['NibrsReportsRecheckedDto'];

/** The two statuses the queue holds (GetNibrsWorkQueueValidator refuses any other). */
export type NibrsQueueStatus = Extract<
  components['schemas']['NibrsReportStatus'],
  'ChangedSinceAcceptance' | 'DeletionNeeded'
>;

export interface NibrsQueueParams {
  /** One of the two statuses, or both when undefined. */
  status: NibrsQueueStatus | undefined;
  page: number;
  size: number;
}

export const nibrsKeys = {
  all: ['nibrs'] as const,
  queue: (params: NibrsQueueParams) => ['nibrs', 'queue', params] as const,
};

export const nibrsQueueQuery = (params: NibrsQueueParams) =>
  queryOptions({
    queryKey: nibrsKeys.queue(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/nibrs/queue', {
          signal,
          params: {
            query: {
              ...(params.status ? { Status: params.status } : {}),
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    // The page shown stays while the next page of the same tab loads, but another tab's rows and count are never shown
    // under this tab's name.
    placeholderData: (previous, previousQuery) =>
      previousQuery?.queryKey[2]?.status === params.status ? keepPreviousData(previous) : undefined,
  });

/**
 * Re-evaluates the stored status of the accepted reports the caller's work queue reaches (nibrs.report), as an edit of
 * each record would; run after a release that changes what is projected. Running it again changes nothing.
 */
export const recheckNibrsReports = () => unwrap(() => api.POST('/api/v1/nibrs/reports/recheck'));
