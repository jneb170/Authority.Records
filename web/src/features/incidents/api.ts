// Incidents over /api/v1/incidents (Modules.Records.UI/Api/IncidentApiEndpoints.cs). One query-key factory, so every
// mutation invalidates exactly what it changed.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Incident = components['schemas']['IncidentDto'];
export type IncidentsPage = components['schemas']['IncidentsPage'];
export type UpdateIncidentRequest = components['schemas']['UpdateIncidentRequest'];
export type CreateIncidentRequest = components['schemas']['CreateIncidentRequest'];
/** A charge as the catalogue search returns it (GET /charges). */
export type Charge = components['schemas']['ChargeDto'];
/** A charge linked to an incident (GET /incidents/{id}/charges). */
export type RecordCharge = components['schemas']['RecordChargeDto'];
export type Location = components['schemas']['LocationDto'];
export type LocationRequest = components['schemas']['LocationRequest'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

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
};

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

export const incidentLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/incidents/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/incidents/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/incidents/${encodeURIComponent(id)}/lock`,
});

export const locationQuery = (id: string) =>
  queryOptions({
    queryKey: ['locations', 'detail', id],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/locations/{id}', { signal, params: { path: { id } } })),
    staleTime: 60_000,
  });

/** The charge catalogue's search, as the charge picker asks it (SearchChargesQuery: active charges only). */
export const chargeSearchQuery = (q: string, effectiveOn: string | undefined) =>
  queryOptions({
    queryKey: ['charges', 'search', q, effectiveOn ?? null],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/charges', { signal, params: { query: { q, effectiveOn } } })),
    staleTime: 60_000,
  });

/** Locations whose address or common place name contains the text: the picker's first page. */
export const locationSearchQuery = (text: string, pageSize = 25) =>
  queryOptions({
    queryKey: ['locations', 'search', text, pageSize],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/locations', {
          signal,
          params: { query: { AddressContains: text, Page: 1, PageSize: pageSize } },
        }),
      ),
    staleTime: 30_000,
  });

export const createLocation = (body: LocationRequest) => unwrap(() => api.POST('/api/v1/locations', { body }));

/** One picklist's active items, in display order. */
export const picklistQuery = (type: string) =>
  queryOptions({
    queryKey: ['picklists', type],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/picklists/{type}', { signal, params: { path: { type } } })),
    staleTime: 5 * 60_000,
  });
