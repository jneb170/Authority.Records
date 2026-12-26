// Cases over /api/v1 (Modules.Records.UI/Api/CaseApiEndpoints.cs, API slice D; the case report and the queue export
// are the output routes'). One query-key factory, so every step invalidates exactly what it changed. Typed search text
// never goes in a URL or a query key's URL: the queue's search is a POST body (Documents/specs/web-cases.md).
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components, paths } from '../../api/schema.gen';

export type CaseListItem = components['schemas']['CaseListItemDto'];
export type CasesPage = components['schemas']['PagedResultOfCaseListItemDto'];
export type CaseCounts = components['schemas']['CaseQueueCountsDto'];
export type CaseloadRow = components['schemas']['CaseloadRowDto'];
export type CaseTaskListItem = components['schemas']['CaseTaskListItemDto'];
export type CaseDetail = components['schemas']['CaseDetailDto'];
export type CaseTask = components['schemas']['CaseTaskDto'];
export type CaseActivity = components['schemas']['CaseActivityDto'];
export type CaseHistoryEntry = components['schemas']['CaseHistoryEntryDto'];
export type CaseClosureRequest = components['schemas']['CaseClosureRequestDto'];
export type CaseSolvability = components['schemas']['CaseSolvabilityDto'];
export type CaseFilings = components['schemas']['CaseFilingsDto'];
export type CaseFiling = components['schemas']['CaseFilingDto'];

/** The queues as CaseQueue numbers them (the route's description; the export takes the same numbers). */
export const CaseQueue = {
  mine: 0,
  unassigned: 1,
  open: 2,
  stalled: 3,
  overdue: 4,
  suspended: 5,
  closed: 6,
  screening: 8,
  approvals: 9,
  filing: 10,
} as const;
export type CaseQueueKey = keyof typeof CaseQueue;

/** A page of one queue, as the list asks for it. */
export interface CaseQueueParams {
  queue: CaseQueueKey;
  page: number;
  size: number;
  /** Kept out of the URL: sent in the body of POST /cases/search. */
  search?: string | undefined;
}

export const caseKeys = {
  all: ['cases'] as const,
  queues: ['cases', 'queue'] as const,
  queue: (params: CaseQueueParams) => ['cases', 'queue', params] as const,
  counts: ['cases', 'counts'] as const,
  caseload: ['cases', 'caseload'] as const,
  myTasks: ['cases', 'my-tasks'] as const,
  detail: (id: string) => ['cases', 'detail', id] as const,
  filings: (id: string) => ['cases', 'detail', id, 'filings'] as const,
  byIncident: (recordNumber: number) => ['cases', 'by-incident', recordNumber] as const,
};

export const caseQueueQuery = (params: CaseQueueParams) =>
  queryOptions({
    queryKey: caseKeys.queue(params),
    queryFn: ({ signal }) =>
      params.search
        ? unwrap(() =>
            api.POST('/api/v1/cases/search', {
              signal,
              body: { queue: CaseQueue[params.queue], search: params.search, page: params.page, pageSize: params.size },
            }),
          )
        : unwrap(() =>
            api.GET('/api/v1/cases', {
              signal,
              params: { query: { Queue: CaseQueue[params.queue], Page: params.page, PageSize: params.size } },
            }),
          ),
    placeholderData: keepPreviousData,
  });

export const caseCountsQuery = queryOptions({
  queryKey: caseKeys.counts,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/cases/counts', { signal })),
});

/** Each investigator's open cases; the server answers it to case.supervise only. */
export const caseloadQuery = queryOptions({
  queryKey: caseKeys.caseload,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/cases/caseload', { signal })),
});

export const myTasksQuery = queryOptions({
  queryKey: caseKeys.myTasks,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/cases/my-tasks', { signal })),
});

export const caseQuery = (id: string) =>
  queryOptions({
    queryKey: caseKeys.detail(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/cases/{caseId}', { signal, params: { path: { caseId: id } } })),
  });

/** The case on an incident, by the incident's record number: 404 when it has none (or it cannot be seen). */
export const caseByIncidentQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: caseKeys.byIncident(recordNumber),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/incidents/by-number/{recordNumber}/case', { signal, params: { path: { recordNumber } } }),
      ),
    retry: false,
  });

export const caseFilingsQuery = (id: string) =>
  queryOptions({
    queryKey: caseKeys.filings(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/cases/{caseId}/filings', { signal, params: { path: { caseId: id } } })),
  });

/** The incident a "no case" page is about, by its record number (its id and status; 404 when it cannot be seen). */
export const incidentByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: ['incidents', 'by-number', recordNumber],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/incidents/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }),
      ),
    retry: false,
  });

/** The queue as the list shows it now, every page of it (up to the export's 500), as CSV. */
export const exportCaseQueue = (params: Pick<CaseQueueParams, 'queue' | 'search'>) => () =>
  api.POST('/api/v1/cases/export', {
    body: { queue: CaseQueue[params.queue], search: params.search || null },
    parseAs: 'blob',
  });

/** The case's report (PDF), with the agency's default sections. */
export const printCaseReport = (caseId: string) => () =>
  api.POST('/api/v1/cases/{caseId}/report', { params: { path: { caseId } }, body: {}, parseAs: 'blob' });

/**
 * The filing packet as a PDF (ExportFilingPacketCommand, logged on the filing): a disclosure's packet as it was sent, or,
 * without a number, a draft's preview built from the record now.
 */
export const printFilingPacket = (filingId: string, disclosureNumber?: number) => () =>
  api.POST('/api/v1/filings/{filingId}/packet/pdf', {
    params: { path: { filingId } },
    body: disclosureNumber === undefined ? {} : { disclosureNumber },
    parseAs: 'blob',
  });

/**
 * A disclosure's packet with the files it sent, as one ZIP (roadmap 1.8, D26; ExportFilingPacketBundleCommand, logged on the
 * filing): the files this user could download one by one, and a manifest that says of any other why it is not there.
 */
export const downloadFilingBundle = (filingId: string, disclosureNumber: number) => () =>
  api.POST('/api/v1/filings/{filingId}/packet/bundle', {
    params: { path: { filingId } },
    body: { disclosureNumber },
    parseAs: 'blob',
  });

/** Opens the case on an incident (case.supervise): 201 with the case, or `{ id }` only for a role that cannot read it. */
export const openCase = (incidentId: string) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/case', { params: { path: { id: incidentId } } }));

export type CaseAssignee = components['schemas']['CaseAssigneeDto'];
export type OrgUnit = components['schemas']['OrgUnitDto'];

/** The users who can hold cases and tasks in the agency. */
export const assigneesQuery = queryOptions({
  queryKey: ['cases', 'assignees'],
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/cases/assignees', { signal })),
});

/** The agency's active units (config.read), parents before children. */
export const unitsQuery = queryOptions({
  queryKey: ['units', 'active'],
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/units', { signal, params: { query: {} } })),
});

/** The JSON body a POST route takes. */
type Body<P extends keyof paths> = paths[P] extends {
  post: { requestBody?: { content: { 'application/json': infer B } } };
}
  ? B
  : never;

/** The case read back (200), or undefined for a role that may take the step but not read cases (204). */
const readBack = (answer: CaseDetail | undefined | null) => answer ?? undefined;

/** The steps on a case (CaseApiEndpoints): each answers the case read back. */
export const caseStepRoutes = {
  assign: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/assign'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/assign', { params: { path: { caseId } }, body }))),
  unassign: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/unassign'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/unassign', { params: { path: { caseId } }, body }))),
  status: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/status'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/status', { params: { path: { caseId } }, body }))),
  suspend: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/suspend'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/suspend', { params: { path: { caseId } }, body }))),
  requestSuspension: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/request-suspension'>) =>
    readBack(
      await unwrap(() => api.POST('/api/v1/cases/{caseId}/request-suspension', { params: { path: { caseId } }, body })),
    ),
  close: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/close'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/close', { params: { path: { caseId } }, body }))),
  requestClosure: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/request-closure'>) =>
    readBack(
      await unwrap(() => api.POST('/api/v1/cases/{caseId}/request-closure', { params: { path: { caseId } }, body })),
    ),
  approve: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/approve-closure'>) =>
    readBack(
      await unwrap(() => api.POST('/api/v1/cases/{caseId}/approve-closure', { params: { path: { caseId } }, body })),
    ),
  returnRequest: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/return-closure'>) =>
    readBack(
      await unwrap(() => api.POST('/api/v1/cases/{caseId}/return-closure', { params: { path: { caseId } }, body })),
    ),
  reopen: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/reopen'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/reopen', { params: { path: { caseId } }, body }))),
  screenIn: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/screen-in'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/screen-in', { params: { path: { caseId } }, body }))),
  screenOut: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/screen-out'>) =>
    readBack(await unwrap(() => api.POST('/api/v1/cases/{caseId}/screen-out', { params: { path: { caseId } }, body }))),
  withdraw: async (caseId: string) =>
    readBack(
      await unwrap(() => api.POST('/api/v1/cases/{caseId}/withdraw-closure-request', { params: { path: { caseId } } })),
    ),
};

/** The report's narratives and supplements (records.read), for the case page and the "supplement it records" choice. */
export const incidentNarrativesQuery = (incidentId: string) =>
  queryOptions({
    queryKey: ['incidents', 'detail', incidentId, 'narratives'],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/narratives', { signal, params: { path: { id: incidentId } } })),
  });

export type SupplementReview = components['schemas']['SupplementReviewDto'];

/**
 * A supplement's review (1.1 PR 6, GET /incidents/{id}/supplements/{narrativeId}/review): its state, history and what
 * this user may do now. Under the report's narratives key, so a change to the narratives reads it again too.
 */
export const supplementReviewQuery = (incidentId: string, narrativeId: string) =>
  queryOptions({
    queryKey: [...incidentNarrativesQuery(incidentId).queryKey, narrativeId, 'review'],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/incidents/{id}/supplements/{narrativeId}/review', {
          signal,
          params: { path: { id: incidentId, narrativeId } },
        }),
      ),
    retry: false,
  });

export type SupplementReviewStep = 'submit' | 'approve' | 'return' | 'withdraw';

/**
 * Sends one supplement review step; resolves to the review as it now stands, or undefined (204) for a role that may
 * take the step but not read the report. Approve, return and withdraw name the pending submission, so a decision on
 * one that has changed meanwhile is refused (`supplement.review.stale`).
 */
export function runSupplementStep(
  incidentId: string,
  narrativeId: string,
  step: SupplementReviewStep,
  reviewId?: string | null,
  comments?: string,
): Promise<SupplementReview | undefined> {
  const params = { path: { id: incidentId, narrativeId } };
  switch (step) {
    case 'submit':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/supplements/{narrativeId}/review/submit', { params }));
    case 'approve':
      return unwrap(() =>
        api.POST('/api/v1/incidents/{id}/supplements/{narrativeId}/review/approve', {
          params,
          body: { reviewId: reviewId ?? null, note: null },
        }),
      );
    case 'return':
      return unwrap(() =>
        api.POST('/api/v1/incidents/{id}/supplements/{narrativeId}/review/return', {
          params,
          body: { reviewId: reviewId ?? null, comments: comments ?? '' },
        }),
      );
    case 'withdraw':
      return unwrap(() =>
        api.POST('/api/v1/incidents/{id}/supplements/{narrativeId}/review/withdraw', {
          params,
          body: { reviewId: reviewId ?? null, note: null },
        }),
      );
  }
}

/** The work on a case (CaseApiEndpoints): each answers 201 with an id, or 204; GET the case to read it. */
export const caseWorkRoutes = {
  logActivity: (caseId: string, body: Body<'/api/v1/cases/{caseId}/activity'>) =>
    unwrap(() => api.POST('/api/v1/cases/{caseId}/activity', { params: { path: { caseId } }, body })),
  assignTask: (caseId: string, body: Body<'/api/v1/cases/{caseId}/tasks'>) =>
    unwrap(() => api.POST('/api/v1/cases/{caseId}/tasks', { params: { path: { caseId } }, body })),
  assessSolvability: async (caseId: string, body: Body<'/api/v1/cases/{caseId}/solvability'>) =>
    readBack(
      await unwrap(() => api.POST('/api/v1/cases/{caseId}/solvability', { params: { path: { caseId } }, body })),
    ),
  changeTask: (
    taskId: string,
    body: NonNullable<paths['/api/v1/case-tasks/{taskId}']['put']['requestBody']>['content']['application/json'],
  ) => unwrap(() => api.PUT('/api/v1/case-tasks/{taskId}', { params: { path: { taskId } }, body })),
  completeTask: (taskId: string, body: Body<'/api/v1/case-tasks/{taskId}/complete'>) =>
    unwrap(() => api.POST('/api/v1/case-tasks/{taskId}/complete', { params: { path: { taskId } }, body })),
  cancelTask: (taskId: string, body: Body<'/api/v1/case-tasks/{taskId}/cancel'>) =>
    unwrap(() => api.POST('/api/v1/case-tasks/{taskId}/cancel', { params: { path: { taskId } }, body })),
  strikeActivity: (activityId: string, body: Body<'/api/v1/case-activities/{activityId}/strike'>) =>
    unwrap(() => api.POST('/api/v1/case-activities/{activityId}/strike', { params: { path: { activityId } }, body })),
};

type FilingBody<P extends keyof paths, M extends 'post' | 'put'> = paths[P] extends {
  [K in M]: { requestBody?: { content: { 'application/json': infer B } } };
}
  ? B
  : never;

/** Filings with the prosecutor (CaseApiEndpoints): each answers 201 with an id, 204, or the disclosure's number. */
export const filingRoutes = {
  start: (caseId: string, body: Body<'/api/v1/cases/{caseId}/filings'>) =>
    unwrap(() => api.POST('/api/v1/cases/{caseId}/filings', { params: { path: { caseId } }, body })),
  update: (filingId: string, body: FilingBody<'/api/v1/filings/{filingId}', 'put'>) =>
    unwrap(() => api.PUT('/api/v1/filings/{filingId}', { params: { path: { filingId } }, body })),
  discard: (filingId: string) =>
    unwrap(() => api.DELETE('/api/v1/filings/{filingId}', { params: { path: { filingId } } })),
  file: (filingId: string, body: Body<'/api/v1/filings/{filingId}/file'>) =>
    unwrap(() => api.POST('/api/v1/filings/{filingId}/file', { params: { path: { filingId } }, body })),
  disclose: (filingId: string, body: Body<'/api/v1/filings/{filingId}/disclose'>) =>
    unwrap(() => api.POST('/api/v1/filings/{filingId}/disclose', { params: { path: { filingId } }, body })),
  decide: (filingId: string, body: Body<'/api/v1/filings/{filingId}/decision'>) =>
    unwrap(() => api.POST('/api/v1/filings/{filingId}/decision', { params: { path: { filingId } }, body })),
  caseNumber: (filingId: string, body: Body<'/api/v1/filings/{filingId}/case-number'>) =>
    unwrap(() => api.POST('/api/v1/filings/{filingId}/case-number', { params: { path: { filingId } }, body })),
};
