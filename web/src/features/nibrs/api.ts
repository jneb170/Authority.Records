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
export type NibrsSubmittedQueueItem = components['schemas']['NibrsSubmittedQueueItemDto'];
export type NibrsSubmittedQueuePage = components['schemas']['PagedResultOfNibrsSubmittedQueueItemDto'];
export type NibrsSubmittedQueueKind = components['schemas']['NibrsSubmittedQueueKind'];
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

export interface NibrsSubmittedQueueParams {
  kind: NibrsSubmittedQueueKind;
  page: number;
  size: number;
}

export const nibrsKeys = {
  all: ['nibrs'] as const,
  submittedQueue: (params: NibrsSubmittedQueueParams) => ['nibrs', 'queue-submitted', params] as const,
  queue: (params: NibrsQueueParams) => ['nibrs', 'queue', params] as const,
  due: (year: number, month: number) => ['nibrs', 'due', year, month] as const,
  submissions: (page: number, size: number) => ['nibrs', 'submissions', 'list', page, size] as const,
  submission: (id: string) => ['nibrs', 'submissions', 'detail', id] as const,
  items: (id: string, params: NibrsItemParams) => ['nibrs', 'submissions', 'detail', id, 'items', params] as const,
  unmatched: (id: string, page: number, size: number) =>
    ['nibrs', 'submissions', 'detail', id, 'unmatched', page, size] as const,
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
 * The queue's submission kinds (GET /nibrs/queue/submitted, roadmap 1.15 PR 6b): reports sent and awaiting the state's
 * answer, rejected by it, or rejected after it accepted them. Each row is a submission's item with its month and sent date.
 */
export const nibrsSubmittedQueueQuery = (params: NibrsSubmittedQueueParams) =>
  queryOptions({
    queryKey: nibrsKeys.submittedQueue(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/nibrs/queue/submitted', {
          signal,
          params: { query: { Kind: params.kind, Page: params.page, PageSize: params.size } },
        }),
      ),
    placeholderData: (previous, previousQuery) =>
      previousQuery?.queryKey[2]?.kind === params.kind ? keepPreviousData(previous) : undefined,
  });

/**
 * Re-evaluates the stored status of the accepted reports the caller's work queue reaches (nibrs.report), as an edit of
 * each record would; run after a release that changes what is projected. Running it again changes nothing.
 */
export const recheckNibrsReports = () => unwrap(() => api.POST('/api/v1/nibrs/reports/recheck'));

// ----- Submissions (roadmap 1.15, PR 8; Documents/specs/1.15-nibrs-submission.md, "HTTP API (PR 6)" and "Screens (PR 8)") ----
// Every route is Modules.Records.UI/Api/NibrsSubmissionApiEndpoints.cs. The reads need nibrs.report, the file, the
// responses' text, the unmatched lines and every change nibrs.submit; the server decides each, and the screens only offer
// what it says a submission's status allows.

export type NibrsDueCounts = components['schemas']['NibrsDueCountsDto'];
export type NibrsSubmissionSummary = components['schemas']['NibrsSubmissionSummaryDto'];
export type NibrsSubmissionPage = components['schemas']['PagedResultOfNibrsSubmissionSummaryDto'];
export type NibrsSubmission = components['schemas']['NibrsSubmissionDto'];
export type NibrsSubmissionStatus = components['schemas']['NibrsSubmissionStatus'];
export type NibrsSubmissionResponse = components['schemas']['NibrsSubmissionResponseDto'];
export type NibrsSubmissionItem = components['schemas']['NibrsSubmissionItemDto'];
export type NibrsSubmissionItemPage = components['schemas']['PagedResultOfNibrsSubmissionItemDto'];
export type NibrsSubmissionOutcome = components['schemas']['NibrsSubmissionOutcome'];
export type NibrsSubmissionAction = components['schemas']['NibrsSubmissionAction'];
export type NibrsSubmissionResult = components['schemas']['NibrsSubmissionResultDto'];
export type NibrsUnmatchedLine = components['schemas']['NibrsUnmatchedLineDto'];
export type NibrsUnmatchedPage = components['schemas']['PagedResultOfNibrsUnmatchedLineDto'];
export type NibrsResponseLoaded = components['schemas']['NibrsSubmissionResponseLoadedDto'];
export type NibrsAcceptance = components['schemas']['NibrsRemainingAcceptedDto'];
export type NibrsReportSourceRequest = components['schemas']['NibrsReportSourceRequest'];
export type PrepareNibrsSubmissionBody = components['schemas']['PrepareNibrsSubmissionRequest'];
/** The item lists a submission's page shows (GET .../items' filter). */
export type NibrsItemFilter = Exclude<components['schemas']['NibrsSubmissionItemFilter'], null>;

export interface NibrsItemParams {
  filter: NibrsItemFilter;
  /** One outcome only, or every outcome when undefined. */
  outcome: NibrsSubmissionOutcome | undefined;
  page: number;
  size: number;
}

/** What a month's submission would take, counted now, with its due day and the agency's months past due. */
export const nibrsDueQuery = (year: number, month: number) =>
  queryOptions({
    queryKey: nibrsKeys.due(year, month),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/nibrs/due', { signal, params: { query: { Year: year, Month: month } } })),
  });

/** The agency's submissions, newest first. */
export const nibrsSubmissionsQuery = (page: number, size: number) =>
  queryOptions({
    queryKey: nibrsKeys.submissions(page, size),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/nibrs/submissions', { signal, params: { query: { Page: page, PageSize: size } } })),
    placeholderData: keepPreviousData,
  });

/** How often a submission being prepared is read again, until it is prepared or failed. */
export const preparingPollMs = 2000;

/**
 * One submission. While it is being prepared it is read again every two seconds, and only then: the build runs in the
 * background and ends on its own, so the reads stop with it (the screens never poll an idle user's data otherwise).
 */
export const nibrsSubmissionQuery = (id: string) =>
  queryOptions({
    queryKey: nibrsKeys.submission(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/nibrs/submissions/{id}', { signal, params: { path: { id } } })),
    refetchInterval: (query) => (query.state.data?.summary.status === 'Preparing' ? preparingPollMs : false),
  });

/** A page of the submission's items this reader may see, in the file's order. */
export const nibrsSubmissionItemsQuery = (id: string, params: NibrsItemParams, enabled = true) =>
  queryOptions({
    queryKey: nibrsKeys.items(id, params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/nibrs/submissions/{id}/items', {
          signal,
          params: {
            path: { id },
            query: {
              Filter: params.filter,
              ...(params.outcome ? { Outcome: params.outcome } : {}),
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    enabled,
    // The page shown stays while the next page of the same list loads, never under another list's name.
    placeholderData: (previous, previousQuery) => {
      const before = previousQuery?.queryKey[5] as NibrsItemParams | undefined;
      return before?.filter === params.filter && before?.outcome === params.outcome
        ? keepPreviousData(previous)
        : undefined;
    },
  });

/** The response lines matched to no item (nibrs.submit). */
export const nibrsUnmatchedQuery = (id: string, page: number, size: number) =>
  queryOptions({
    queryKey: nibrsKeys.unmatched(id, page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/nibrs/submissions/{id}/results', {
          signal,
          params: { path: { id }, query: { Unmatched: true, Page: page, PageSize: size } },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/** Asks for a month's submission; the answer is its id at once, and it is built in the background. */
export const prepareNibrsSubmission = (body: PrepareNibrsSubmissionBody) =>
  unwrap(() => api.POST('/api/v1/nibrs/submissions', { body }));

/** The submission's file, for the clerk to upload in the state's portal; the first download is recorded. */
export const nibrsSubmissionFile = (id: string) => () =>
  api.GET('/api/v1/nibrs/submissions/{id}/file', { params: { path: { id } }, parseAs: 'blob' });

/** A stored response file, byte for byte as loaded. */
export const nibrsResponseFile = (id: string, responseId: string) => () =>
  api.GET('/api/v1/nibrs/submissions/{id}/responses/{responseId}', {
    params: { path: { id, responseId } },
    parseAs: 'blob',
  });

export const discardNibrsSubmission = (id: string, notUploaded: boolean) =>
  unwrap(() => api.POST('/api/v1/nibrs/submissions/{id}/discard', { params: { path: { id } }, body: { notUploaded } }));

export const recordNibrsSubmissionSent = (id: string, sentOn: string, stateReference: string | null) =>
  unwrap(() =>
    api.POST('/api/v1/nibrs/submissions/{id}/sent', { params: { path: { id } }, body: { sentOn, stateReference } }),
  );

export const withdrawNibrsSubmission = (id: string) =>
  unwrap(() => api.POST('/api/v1/nibrs/submissions/{id}/withdrawal', { params: { path: { id } } }));

/**
 * Loads a response file: the file itself is the body, as text/plain, byte for byte (never read and re-encoded here).
 * The body is the File, which can be sent again after an antiforgery refusal.
 */
export const loadNibrsResponse = (
  id: string,
  file: Blob,
  query: { fileName: string; receivedOn: string | undefined; thisSubmissionConfirmed: boolean },
) =>
  unwrap(() =>
    api.POST('/api/v1/nibrs/submissions/{id}/responses', {
      params: {
        path: { id },
        query: {
          FileName: query.fileName,
          ...(query.receivedOn ? { ReceivedOn: query.receivedOn } : {}),
          ...(query.thisSubmissionConfirmed ? { ThisSubmissionConfirmed: true } : {}),
        },
      },
      body: file as unknown as components['schemas']['IFormFile'],
      bodySerializer: (body: unknown) => body as Blob,
      headers: { 'Content-Type': 'text/plain' },
    }),
  );

export const removeNibrsResponse = (id: string, responseId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/nibrs/submissions/{id}/responses/{responseId}', { params: { path: { id, responseId } } }),
  );

export const acceptRemainingNibrsItems = (id: string, acceptedOn: string, nothingElseReported: boolean) =>
  unwrap(() =>
    api.POST('/api/v1/nibrs/submissions/{id}/acceptance', {
      params: { path: { id } },
      body: { acceptedOn, nothingElseReported },
    }),
  );

export const recordNibrsItemOutcome = (
  id: string,
  itemId: string,
  body: { outcome: NibrsSubmissionOutcome; errors: string[]; answeredOn: string },
) =>
  unwrap(() =>
    api.PUT('/api/v1/nibrs/submissions/{id}/items/{itemId}/outcome', { params: { path: { id, itemId } }, body }),
  );

export const recordNibrsStateCopy = (id: string, itemId: string, receivedOn: string) =>
  unwrap(() =>
    api.POST('/api/v1/nibrs/submissions/{id}/items/{itemId}/state-copy', {
      params: { path: { id, itemId } },
      body: { receivedOn },
    }),
  );
