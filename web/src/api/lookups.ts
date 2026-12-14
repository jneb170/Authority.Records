// Lookups that several record screens share: the location index (search, read, create), the charge catalogue's
// search and picklists. Used by the shared pickers (components/LocationPicker.tsx, components/ChargePicker.tsx).
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';
import { addressSearchTerms, mergeById } from '../features/locations/addressSearch';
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

/**
 * Whether each charge was in effect on a date (GET /charges/in-effect, the server's rule: a row of the first state list
 * the agency imported counts as in effect before that list's date, so a charge's raw dates must not be compared on
 * screen). 1 to 100 ids, charge.read. Charges outside the agency's catalogue are left out of the answer.
 */
export const chargesInEffectQuery = (on: string, ids: readonly string[]) => {
  const sorted = [...new Set(ids)].sort();
  return queryOptions({
    queryKey: ['charges', 'in-effect', on, sorted],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/charges/in-effect', { signal, params: { query: { on, ids: sorted } } })),
    staleTime: 60_000,
  });
};

/** The charges of a record in effect on a date, by id; undefined where the server has not said (or does not know). */
export const inEffectById = (answer: readonly { chargeId: string; inEffect: boolean }[] | undefined) =>
  new Map((answer ?? []).map((a) => [a.chargeId, a.inEffect]));

/** The location picker's search for what was typed: the text itself and the address without its direction and type. */
export const locationSearchQuery = (text: string, pageSize = 25) =>
  queryOptions({
    queryKey: ['locations', 'search', text, pageSize],
    queryFn: async ({ signal }) => {
      const [typed, ...others] = addressSearchTerms(text);
      if (typed === undefined) return { items: [] };
      const search = (addressContains: string) =>
        // POST /locations/search, so an address never travels in a URL (#342).
        unwrap(() => api.POST('/api/v1/locations/search', { signal, body: { addressContains, page: 1, pageSize } }));
      // The typed text is the search that always counted: its failure is the picker's. The narrower ones are extra
      // and are left out when they fail.
      const [first, rest] = await Promise.all([search(typed), Promise.allSettled(others.map(search))]);
      const extra = rest.flatMap((r) => (r.status === 'fulfilled' ? [r.value.items] : []));
      // Only the rows are the answer: the first search's counts do not describe the joined list.
      return { items: mergeById([first.items, ...extra]).slice(0, pageSize) };
    },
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
