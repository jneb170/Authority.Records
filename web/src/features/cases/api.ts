// Cases over /api/v1 (Modules.Records.UI/Api/CaseApiEndpoints.cs, API slice D; the case report and the queue export
// are the output routes'). One query-key factory, so every step invalidates exactly what it changed. Typed search text
// never goes in a URL or a query key's URL: the queue's search is a POST body (Documents/specs/web-cases.md).
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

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
export type IncidentArrestLink = components['schemas']['IncidentArrestLinkDto'];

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
  assignees: ['cases', 'assignees'] as const,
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

/** The arrests linked to the case's incident (arrest.read and incident.read). */
export const incidentArrestsQuery = (incidentId: string) =>
  queryOptions({
    queryKey: ['incidents', 'detail', incidentId, 'arrests'],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/arrests', { signal, params: { path: { id: incidentId } } })),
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

/** Opens the case on an incident (case.supervise): 201 with the case, or `{ id }` only for a role that cannot read it. */
export const openCase = (incidentId: string) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/case', { params: { path: { id: incidentId } } }));
