// Incidents over /api/v1/incidents (Modules.Records.UI/Api/IncidentApiEndpoints.cs). One query-key factory, so every
// mutation invalidates exactly what it changed.
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Incident = components['schemas']['IncidentDto'];
export type IncidentsPage = components['schemas']['IncidentsPage'];
export type UpdateIncidentRequest = components['schemas']['UpdateIncidentRequest'];
export type CreateIncidentRequest = components['schemas']['CreateIncidentRequest'];

/** A charge linked to an incident (GET /incidents/{id}/charges). */
export type RecordCharge = components['schemas']['RecordChargeDto'];
// The shared lookups the incident screens use (locations, charges, picklists) live in api/lookups.ts.
export type { Charge, Location, LocationRequest, PicklistItem } from '../../api/lookups';

/** The list's filters, sort and page, as they appear in the URL (see routes.tsx). */
export interface IncidentListParams {
  q?: string | undefined;
  status?: string | undefined;
  from?: string | undefined;
  to?: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
  /** The deleted reports instead of the current ones (incident.delete). */
  deleted?: boolean | undefined;
}

/** The server's sort keys (IncidentListSortFields). */
export const IncidentSort = {
  recordNumber: 'id',
  incidentNum: 'incident',
  description: 'description',
  status: 'status',
  arrests: 'arrests',
  created: 'created',
} as const;

export const incidentKeys = {
  all: ['incidents'] as const,
  list: (params: IncidentListParams) => ['incidents', 'list', params] as const,
  detail: (id: string) => ['incidents', 'detail', id] as const,
  charges: (id: string) => ['incidents', 'detail', id, 'charges'] as const,
  readiness: (id: string) => ['incidents', 'detail', id, 'readiness'] as const,
  review: (id: string) => ['incidents', 'detail', id, 'review'] as const,
  deleted: (params: IncidentListParams) => ['incidents', 'deleted', params] as const,
};

export type IncidentReadiness = components['schemas']['IncidentReadinessDto'];
export type IncidentReview = components['schemas']['IncidentReviewDto'];

/**
 * For a sub-read of one incident that a deleted record does not have (readiness, review: their routes answer 404):
 * `enabled` evaluated when a fetch is decided, from the cached record. A delete marks the record deleted in the cache
 * at once, and an invalidation in the same tick (the lock's release on leaving edit mode) then skips these reads,
 * where an `enabled` from the last render would still let them through.
 */
export const unlessDeleted = (queryClient: QueryClient, id: string) => () =>
  !queryClient.getQueryData<Incident>(incidentKeys.detail(id))?.isDeleted;

/**
 * Where the report stands in review and whether the agency requires approval now (GET /incidents/{id}/review, 1.1).
 * The editor reads `approvalRequired` from it (review/approval.ts); 1.1's screens read the rest.
 */
export const incidentReviewQuery = (id: string) =>
  queryOptions({
    queryKey: incidentKeys.review(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/review', { signal, params: { path: { id } } })),
  });
export type PossibleDuplicate = components['schemas']['PossibleDuplicateIncidentDto'];
export type PossibleDuplicatesRequest = components['schemas']['PossibleDuplicateIncidentsRequest'];

export const incidentListQuery = (params: IncidentListParams) =>
  queryOptions({
    queryKey: incidentKeys.list(params),
    queryFn: ({ signal }) => fetchIncidentList(params, signal),
    placeholderData: keepPreviousData,
  });

/** One page of the agency's incidents (GET /incidents), for a query under another key. */
export const fetchIncidentList = (params: IncidentListParams, signal?: AbortSignal) =>
  unwrap(() =>
    api.GET('/api/v1/incidents', {
      signal,
      params: {
        query: {
          IncidentNum: params.q || undefined,
          Status: params.status || undefined,
          CreatedFrom: params.from || undefined,
          CreatedTo: params.to || undefined,
          Sort: params.sort,
          Descending: params.desc,
          Page: params.page,
          PageSize: params.size,
        },
      },
    }),
  );

export const incidentQuery = (id: string) =>
  queryOptions({
    queryKey: incidentKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/incidents/{id}', { signal, params: { path: { id } } })),
  });

/** What the agency requires before the report is opened or closed, and what is missing (GetIncidentReadinessQuery). */
export const incidentReadinessQuery = (id: string) =>
  queryOptions({
    queryKey: incidentKeys.readiness(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/readiness', { signal, params: { path: { id } } })),
  });

/** The deleted list (incident.delete), with the list's filters, sort and page. */
export const deletedIncidentListQuery = (params: IncidentListParams) =>
  queryOptions({
    queryKey: incidentKeys.deleted(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/incidents/deleted', {
          signal,
          params: {
            query: {
              IncidentNum: params.q || undefined,
              Status: params.status || undefined,
              CreatedFrom: params.from || undefined,
              CreatedTo: params.to || undefined,
              Sort: params.sort,
              Descending: params.desc,
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/** An incident by its record number, as the classic pages address it. */
export const incidentByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: ['incidents', 'by-number', recordNumber],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/incidents/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }),
      ),
  });

/** Other reports that may be of the same call: a warning only (FindPossibleDuplicateIncidentsQuery). */
export const possibleDuplicatesQuery = (body: PossibleDuplicatesRequest) =>
  queryOptions({
    queryKey: ['incidents', 'possible-duplicates', body],
    queryFn: ({ signal }) => unwrap(() => api.POST('/api/v1/incidents/possible-duplicates', { signal, body })),
    staleTime: 30_000,
  });

/** A lifecycle step: a transition, the delete or the restore. Answers the record read back when there is one. */
export async function runLifecycle(
  id: string,
  request: 'open' | 'close' | 'archive' | 'reopen' | 'void' | 'delete' | 'restore',
  reason?: string,
): Promise<Incident | undefined> {
  const path = { params: { path: { id } } };
  switch (request) {
    case 'open':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/open', path));
    case 'close':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/close', path));
    case 'archive':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/archive', path));
    case 'reopen':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/reopen', { ...path, body: { reason: reason ?? '' } }));
    case 'void':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/void', { ...path, body: { reason: reason ?? '' } }));
    case 'restore':
      return unwrap(() => api.POST('/api/v1/incidents/{id}/restore', path));
    case 'delete':
      await unwrap(() => api.DELETE('/api/v1/incidents/{id}', path));
      return undefined;
  }
}

export const incidentChargesQuery = (id: string) =>
  queryOptions({
    queryKey: incidentKeys.charges(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/charges', { signal, params: { path: { id } } })),
  });

/**
 * Creates a draft. The 201 carries the incident read back; when that read failed it carries only the record number
 * (CreatedRecordResponse, IncidentApiEndpoints.CreateAsync), which the caller must handle: the report exists.
 */
export async function createIncident(body: CreateIncidentRequest): Promise<Incident | { recordNumber: number }> {
  const created: unknown = await unwrap(() => api.POST('/api/v1/incidents', { body }));
  if (created && typeof created === 'object' && 'id' in created) return created as Incident;
  const recordNumber = (created as { recordNumber?: unknown } | undefined)?.recordNumber;
  return { recordNumber: typeof recordNumber === 'number' ? recordNumber : 0 };
}

export const saveIncident = (id: string, body: UpdateIncidentRequest) =>
  unwrap(() => api.PUT('/api/v1/incidents/{id}', { params: { path: { id } }, body }));

/**
 * The incident's lock routes. `amendmentReason` (1.1 PR 3): while it returns a reason, acquiring takes the approved
 * report for editing in an amendment with that reason (POST /amendments), which takes the lock too; a plain lock on an
 * approved report is refused. The screen sets it from the amendment dialog just before Modify.
 */
export const incidentLockRoutes = (id: string, amendmentReason?: () => string | undefined) => ({
  acquire: () => {
    const reason = amendmentReason?.();
    return reason
      ? unwrap(() => api.POST('/api/v1/incidents/{id}/amendments', { params: { path: { id } }, body: { reason } }))
      : unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id } } }));
  },
  renew: () => unwrap(() => api.POST('/api/v1/incidents/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/incidents/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/incidents/${encodeURIComponent(id)}/lock`,
});

export type Narrative = components['schemas']['NarrativeDto'];
export type UpdateNarrativeRequest = components['schemas']['UpdateNarrativeRequest'];

export const narrativeKeys = {
  list: (incidentId: string) => ['incidents', 'detail', incidentId, 'narratives'] as const,
};

/** The report's narratives and supplements, in display order (deleted ones are not listed). */
export const narrativesQuery = (incidentId: string) =>
  queryOptions({
    queryKey: narrativeKeys.list(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/narratives', { signal, params: { path: { id: incidentId } } })),
  });

/** Adds a report narrative (never a supplement: those are the case page's). Saved at once, as the page does. */
export const addNarrative = (incidentId: string, title: string, content: string) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/narratives', {
      params: { path: { id: incidentId } },
      body: { title, content, asSupplement: false },
    }),
  );

/** Saves a narrative's title and text; requires the narrative's own lock. */
export const saveNarrative = (id: string, body: UpdateNarrativeRequest) =>
  unwrap(() => api.PUT('/api/v1/narratives/{id}', { params: { path: { id } }, body }));

export const deleteNarrative = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/narratives/{id}', { params: { path: { id } } }));

export const narrativeLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/narratives/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/narratives/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/narratives/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/narratives/${encodeURIComponent(id)}/lock`,
});
