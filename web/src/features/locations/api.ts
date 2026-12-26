// The Master Location Index over /api/v1/locations (Modules.Records.UI/Api/LocationApiEndpoints.cs) and the
// picklists its form reads. One query-key factory, so every mutation invalidates exactly what it changed.
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Location = components['schemas']['LocationDto'];
export type LocationsPage = components['schemas']['PagedResultOfLocationDto'];
export type LocationRequest = components['schemas']['LocationRequest'];
export type UpdateLocationRequest = components['schemas']['UpdateLocationRequest'];
export type FindLocationMatchesRequest = components['schemas']['FindLocationMatchesQuery'];
export type LocationMatch = components['schemas']['LocationMatchDto'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

/** The list's filters, sort and page, as they appear in the URL (see routes.tsx). */
export interface LocationListParams {
  q?: string | undefined;
  city?: string | undefined;
  state?: string | undefined;
  zip?: string | undefined;
  place?: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (LocationListSortFields). */
export const LocationSort = {
  recordNumber: 'num',
  address: 'address',
  city: 'city',
  zip: 'zip',
  place: 'place',
} as const;

/** The picklists the location form uses (PicklistTypes.cs). */
export const LocationPicklists = {
  direction: 'Direction',
  streetType: 'StreetType',
  state: 'State',
  country: 'Country',
} as const;

export const locationKeys = {
  all: ['locations'] as const,
  lists: ['locations', 'list'] as const,
  list: (params: LocationListParams) => ['locations', 'list', params] as const,
  allMatches: ['locations', 'matches'] as const,
  matches: (request: FindLocationMatchesRequest | undefined) => ['locations', 'matches', request ?? null] as const,
  // Shared with the incident editor's location line (features/incidents/api.ts), so a save here refreshes it there.
  detail: (id: string) => ['locations', 'detail', id] as const,
};

/**
 * After a location changed: every read of them is stale, and those on screen are read again. The possible matches are not: asking for
 * them is a search in the audit log, and the answer to what was just saved would be the record itself. They are asked for afresh the
 * next time that place is typed.
 */
export const refreshLocations = async (queryClient: QueryClient) => {
  await queryClient.invalidateQueries({ queryKey: locationKeys.allMatches, refetchType: 'none' });
  await queryClient.invalidateQueries({
    queryKey: locationKeys.all,
    predicate: ({ queryKey }) => queryKey[1] !== locationKeys.allMatches[1],
  });
};

export const locationListQuery = (params: LocationListParams) =>
  queryOptions({
    queryKey: locationKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        // POST /locations/search: the GET's filters in a body, so an address never travels in a URL (#342).
        api.POST('/api/v1/locations/search', {
          signal,
          body: {
            addressContains: params.q || undefined,
            city: params.city || undefined,
            stateId: params.state || undefined,
            zip: params.zip || undefined,
            commonPlaceName: params.place || undefined,
            sort: params.sort,
            descending: params.desc,
            page: params.page,
            pageSize: params.size,
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

// Locations being deleted from this screen. Their reads wait while the delete runs: a re-read that the lock's release
// starts in the same tick would otherwise reach the server after the delete and answer 404.
const beingDeleted = new Set<string>();
export const locationDeletion = {
  begin: (id: string) => void beingDeleted.add(id),
  end: (id: string) => void beingDeleted.delete(id),
};
/** `enabled` for the reads of one location, evaluated when a fetch is decided rather than at the last render. */
export const unlessDeleted = (id: string) => () => !beingDeleted.has(id);

/** A location by its record number (GET /locations/by-number/{n}): the by-number route's read, which then opens it by id. */
export const locationByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: ['locations', 'by-number', recordNumber],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/locations/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }),
      ),
  });

export const locationQuery = (id: string) =>
  queryOptions({
    queryKey: locationKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/locations/{id}', { signal, params: { path: { id } } })),
  });

/**
 * The locations that may be the one being entered, the most likely first (POST /locations/matches, D12): what is typed goes in the
 * body, never a URL (#342). Each call is a search in the audit log, so an answer is kept for a while and nothing is asked again.
 */
export const locationMatchesQuery = (request: FindLocationMatchesRequest | undefined) =>
  queryOptions({
    queryKey: locationKeys.matches(request),
    queryFn: ({ signal }) => unwrap(() => api.POST('/api/v1/locations/matches', { signal, body: request ?? {} })),
    enabled: request !== undefined,
    retry: false,
    staleTime: 60_000,
    refetchOnWindowFocus: false,
  });

/**
 * The premise types: the NIBRS location types (GET /nibrs/code-lists, which needs incident.read), under the key the incident's NIBRS
 * section reads them by.
 */
export const premiseTypesQuery = queryOptions({
  queryKey: ['nibrs-code-lists'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/nibrs/code-lists', { signal })),
  staleTime: Infinity,
  select: (lists) => lists.locationType.codes,
});

/** A picklist's active items, in display order (GET /api/v1/picklists/{type}). They change rarely. */
export const picklistQuery = (type: string) =>
  queryOptions({
    queryKey: ['picklists', type],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/picklists/{type}', { signal, params: { path: { type } } })),
    staleTime: 10 * 60_000,
  });

/** Whether a write's answer is the location itself (the read-back), not a bare `{ recordNumber }` or nothing. */
export function isLocation(value: unknown): value is Location {
  return typeof value === 'object' && value !== null && 'id' in value && 'streetAddress' in value;
}

// The create and save routes answer the read-back location (201 or 200), a bare `{ recordNumber }` (201, a role
// that may write but not read it), or nothing (204). The OpenAPI document names only the location, so the answer is
// checked here rather than trusted as a type.
export const createLocation = async (body: LocationRequest) => {
  const created: unknown = await unwrap(() => api.POST('/api/v1/locations', { body }));
  const recordNumber =
    typeof created === 'object' && created !== null && 'recordNumber' in created
      ? Number((created as { recordNumber: unknown }).recordNumber)
      : undefined;
  return { location: isLocation(created) ? created : undefined, recordNumber };
};

export const saveLocation = async (id: string, body: UpdateLocationRequest) => {
  const saved: unknown = await unwrap(() => api.PUT('/api/v1/locations/{id}', { params: { path: { id } }, body }));
  return isLocation(saved) ? saved : undefined;
};

export const locationLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/locations/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/locations/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/locations/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/locations/${encodeURIComponent(id)}/lock`,
});

/** Soft delete (needs location.delete; refused while another user holds the lock). The location then reads as 404. */
export const deleteLocation = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/locations/{id}', { params: { path: { id } } }));

/** Undo a delete (location.delete). Answers the restored location. */
export const restoreLocation = (id: string) =>
  unwrap(() => api.POST('/api/v1/locations/{id}/restore', { params: { path: { id } } }));

const sortedIds = (ids: readonly (string | null | undefined)[]) =>
  [...new Set(ids.filter((id): id is string => Boolean(id)))].sort();

/**
 * Users' display names by id (GET /api/v1/users/display-names, records.read; names only, the jurisdiction's users).
 * Ids it does not know are left out, so a caller shows its neutral wording for them.
 */
export const displayNamesQuery = (ids: readonly (string | null | undefined)[]) => {
  const wanted = sortedIds(ids).slice(0, 100);
  return queryOptions({
    queryKey: ['users', 'display-names', wanted] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/display-names', { signal, params: { query: { ids: wanted } } })),
    enabled: wanted.length > 0,
    staleTime: 5 * 60_000,
  });
};

/**
 * Picklist items' labels by id, retired items and other agencies' items in the jurisdiction included
 * (GET /api/v1/picklist-items, picklist.read): the labels for ids the agency's own active list does not have.
 */
export const picklistLabelsQuery = (ids: readonly (string | null | undefined)[]) => {
  const wanted = sortedIds(ids);
  return queryOptions({
    queryKey: ['picklists', 'labels', wanted] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/picklist-items', { signal, params: { query: { ids: wanted } } })),
    enabled: wanted.length > 0,
    staleTime: 10 * 60_000,
  });
};

/** The map settings, shared with the other screens that show a map (maps/mapSettings.ts). */
export { mapSettingsQuery } from '../../maps/mapSettings';

/** The list as filtered and sorted, every page of it, as CSV (POST /locations/export); the filters go in the body. */
export const exportLocationList = (params: LocationListParams) => () =>
  api.POST('/api/v1/locations/export', {
    body: {
      addressContains: params.q || undefined,
      city: params.city || undefined,
      stateId: params.state || undefined,
      zip: params.zip || undefined,
      commonPlaceName: params.place || undefined,
      sort: params.sort,
      descending: params.desc,
    },
    parseAs: 'blob',
  });
