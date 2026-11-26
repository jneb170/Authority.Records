// Incidents over /api/v1/incidents (Modules.Records.UI/Api/IncidentApiEndpoints.cs). One query-key factory, so every
// mutation invalidates exactly what it changed.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Incident = components['schemas']['IncidentDto'];
export type IncidentsPage = components['schemas']['IncidentsPage'];
export type UpdateIncidentRequest = components['schemas']['UpdateIncidentRequest'];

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
};

export const incidentListQuery = (params: IncidentListParams) =>
  queryOptions({
    queryKey: incidentKeys.list(params),
    queryFn: ({ signal }) =>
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
      ),
    placeholderData: keepPreviousData,
  });

export const incidentQuery = (id: string) =>
  queryOptions({
    queryKey: incidentKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/incidents/{id}', { signal, params: { path: { id } } })),
  });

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
