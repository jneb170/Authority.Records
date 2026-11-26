// Lookups that several record screens share: the location index (search, read, create), the charge catalogue's
// search and picklists. Used by the shared pickers (components/LocationPicker.tsx, components/ChargePicker.tsx).
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';
import type { components } from './schema.gen';

/** A charge as the catalogue search returns it (GET /charges). */
export type Charge = components['schemas']['ChargeDto'];
export type Location = components['schemas']['LocationDto'];
export type LocationRequest = components['schemas']['LocationRequest'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

/** The charge catalogue's search, as the charge picker asks it (SearchChargesQuery: active charges only). */
export const chargeSearchQuery = (q: string, effectiveOn: string | undefined, citationEligibleOnly?: boolean) =>
  queryOptions({
    queryKey: ['charges', 'search', q, effectiveOn ?? null, citationEligibleOnly ?? false],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/charges', {
          signal,
          params: { query: { q, effectiveOn, citationEligibleOnly: citationEligibleOnly || undefined } },
        }),
      ),
    staleTime: 60_000,
  });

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

export const locationQuery = (id: string) =>
  queryOptions({
    queryKey: ['locations', 'detail', id],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/locations/{id}', { signal, params: { path: { id } } })),
    staleTime: 60_000,
  });
