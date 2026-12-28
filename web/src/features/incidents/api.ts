// Incidents over /api/v1/incidents (Modules.Records.UI/Api/IncidentApiEndpoints.cs). One query-key factory, so every
// mutation invalidates exactly what it changed.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Incident = components['schemas']['IncidentDto'];
export type IncidentsPage = components['schemas']['IncidentsPage'];
export type UpdateIncidentRequest = components['schemas']['UpdateIncidentRequest'];
export type CreateIncidentRequest = components['schemas']['CreateIncidentRequest'];

/** A charge linked to an incident (GET /incidents/{id}/charges). */
export type RecordCharge = components['schemas']['RecordChargeDto'];
export type OfficerOfRecord = components['schemas']['OfficerOfRecordDto'];
export type OfficerOfRecordRequest = components['schemas']['OfficerOfRecordRequest'];
export type OfficerChoice = components['schemas']['OfficerChoiceDto'];
// The shared lookups the incident screens use (locations, charges, picklists) live in api/lookups.ts.
export type { Charge, Location, PicklistItem } from '../../api/lookups';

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
  arrests: (id: string) => ['incidents', 'detail', id, 'arrests'] as const,
  citations: (id: string) => ['incidents', 'detail', id, 'citations'] as const,
  deleted: (params: IncidentListParams) => ['incidents', 'deleted', params] as const,
  officerChoices: ['incidents', 'officer-choices'] as const,
};

/**
 * The agency's users a record can name as its officers: a report (GET /incidents/officer-choices, needs incident.write), an
 * arrest (/arrests/officer-choices, arrest.write) or a field contact (/field-contacts/officer-choices,
 * fieldcontact.write); `canReport` says who may answer for that record.
 */
export const officerChoicesQuery = (record: 'incident' | 'arrest' | 'field-contact' = 'incident') =>
  queryOptions({
    queryKey:
      record === 'incident'
        ? incidentKeys.officerChoices
        : ([record === 'arrest' ? 'arrests' : 'field-contacts', 'officer-choices'] as const),
    queryFn: ({ signal }) =>
      unwrap(() =>
        record === 'arrest'
          ? api.GET('/api/v1/arrests/officer-choices', { signal })
          : record === 'field-contact'
            ? api.GET('/api/v1/field-contacts/officer-choices', { signal })
            : api.GET('/api/v1/incidents/officer-choices', { signal }),
      ),
    staleTime: 5 * 60_000,
  });

export type IncidentReadiness = components['schemas']['IncidentReadinessDto'];
export type IncidentReview = components['schemas']['IncidentReviewDto'];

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

/**
 * The list as filtered and sorted, every page of it, as CSV (POST /incidents/export). The filters go in the body, as
 * the list query sends them, never in the URL.
 */
export const exportIncidentList = (params: IncidentListParams) => () =>
  api.POST('/api/v1/incidents/export', {
    body: {
      incidentNum: params.q || null,
      status: params.status || null,
      createdFrom: params.from || null,
      createdTo: params.to || null,
      sort: params.sort ?? null,
      descending: params.desc ?? null,
    },
    parseAs: 'blob',
  });

/** The report as a PDF with the agency's default sections (POST /incidents/{id}/report). */
export const printIncidentReport = (id: string) => () =>
  api.POST('/api/v1/incidents/{id}/report', { params: { path: { id } }, body: null, parseAs: 'blob' });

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

/**
 * Corrects the incident number, with the reason (the owner's ruling of 14 December 2026): the incident as it now stands,
 * or undefined for a role that may correct but not read it (204).
 */
export function correctIncidentNumber(
  id: string,
  incidentNumber: string,
  reason: string,
): Promise<Incident | undefined> {
  return unwrap(() =>
    api.POST('/api/v1/incidents/{id}/correct-number', { params: { path: { id } }, body: { incidentNumber, reason } }),
  );
}

export type LinkedArrest = components['schemas']['ArrestDto'];
export type LinkedCitation = components['schemas']['CitationDto'];

/** The arrests linked to the report (GET /incidents/{id}/arrests, arrest.read), as the classic page lists them. */
export const incidentArrestsQuery = (id: string) =>
  queryOptions({
    queryKey: incidentKeys.arrests(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/arrests', { signal, params: { path: { id } } })),
  });

/** The citations linked to the report (GET /incidents/{id}/citations, citation.read). */
export const incidentCitationsQuery = (id: string) =>
  queryOptions({
    queryKey: incidentKeys.citations(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/citations', { signal, params: { path: { id } } })),
  });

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
 * Takes an approved report for editing (1.1 PR 3): opens an amendment with the reason and takes the lock, as
 * `POST /lock` does. Passed to `useRecordLock`'s `startEditing` as the acquire wherever the review's
 * `actions.modifyNeedsAmendment` is set.
 */
export const startAmendment = (id: string, reason: string) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/amendments', { params: { path: { id } }, body: { reason } }));

/** A plain lock on an approved report, refused (1.1 PR 3c): editing it needs a reason (`startAmendment`). */
export const amendmentRequiredCode = 'incident.amendment.required';

export const incidentLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/incidents/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/incidents/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/incidents/${encodeURIComponent(id)}/lock`,
});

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

/** Adds a report narrative (a supplement is `addSupplement`'s). Saved at once, as the page does. */
export const addNarrative = (incidentId: string, title: string, content: string, kindId: string | null = null) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/narratives', {
      params: { path: { id: incidentId } },
      body: { title, content, asSupplement: false, kindId },
    }),
  );

/** A supplement on an open or closed report (post-MVP item 3): who may write one is the agency's choice, as the review's
 * `actions.canWriteSupplement` reports it. */
export const addSupplement = (incidentId: string, title: string, content: string, kindId: string | null = null) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/narratives', {
      params: { path: { id: incidentId } },
      body: { title, content, asSupplement: true, kindId },
    }),
  );
