// The agency's charge catalog as an administrator keeps it (classic retirement B5b; Modules.Records.UI/Api/ChargeAdminApiEndpoints.cs):
// the whole catalog with inactive rows, rows a later DPS list closed and rows of another state's law; the agency's state
// with every state's offense levels; adding and saving an agency-defined row, switching a row off and on, deleting an
// agency-defined row; and the two Texas DPS imports. Every change needs admin.charges and the reads charge.read, as the
// pickers' do; the server refuses each itself (the imports also outside Texas).
//
// The keys sit under the pickers' ['charges'] (api/lookups.ts); a change invalidates the catalog and the pickers' reads, so
// every picker reads the catalog afresh (a switched-off charge leaves them, a new one joins), but not the states, which
// no change here touches.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, postFormWithProgress, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Charge = components['schemas']['ChargeDto'];
export type ChargeStates = components['schemas']['ChargeStatesDto'];
export type OffenseLevel = components['schemas']['OffenseLevel'];
export type ChargeBody = components['schemas']['CreateChargeRequest'];
export type OffenseCodeImportResult = components['schemas']['DpsOffenseCodeImportResult'];
export type NibrsMappingImportResult = components['schemas']['DpsNibrsMappingImportResult'];
export type ChargeSearchList = components['schemas']['ChargeSearchListDto'];
export type ChargeShorthand = components['schemas']['ChargeShorthandDto'];
export type MovedUpCharge = components['schemas']['MovedUpChargeDto'];

/** What the catalog shows: words typed, and the switches for inactive and superseded rows. */
export interface CatalogSearch {
  q: string;
  includeInactive: boolean;
  includeHistorical: boolean;
}

export const chargeKeys = {
  states: ['charges', 'admin', 'states'] as const,
  /** Every catalog search, the screen's. */
  catalogs: ['charges', 'admin', 'catalog'] as const,
  catalog: (search: CatalogSearch) => ['charges', 'admin', 'catalog', search] as const,
  /** The agency's shorthand and the charges it moved up (post-MVP item 11). */
  searchList: ['charges', 'admin', 'search-list'] as const,
  /** The pickers' reads (api/lookups.ts, the report builder's labels): what a change can make out of date. */
  pickers: [
    ['charges', 'search'],
    ['charges', 'in-effect'],
    ['charges', 'labels'],
  ] as const,
};

/** The agency's state, whether it has the DPS list, and every state's levels. Fixed but for the agency's state. */
export const chargeStatesQuery = queryOptions({
  queryKey: chargeKeys.states,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/admin/charges/states', { signal })),
  staleTime: 5 * 60_000,
});

/** The catalog by name, at most catalogLimit rows; every state's rows. */
export const chargeCatalogQuery = (search: CatalogSearch) =>
  queryOptions({
    queryKey: chargeKeys.catalog(search),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/admin/charges', {
          signal,
          params: {
            query: {
              q: search.q.trim() || undefined,
              includeInactive: search.includeInactive,
              includeHistorical: search.includeHistorical,
            },
          },
        }),
      ),
    // While the next search is asked, the last answer stays on screen rather than a loading line on every word typed.
    placeholderData: keepPreviousData,
  });

/** The most rows the server answers (SearchChargesHandler.MaxResults). */
export const catalogLimit = 100;

export const addCharge = (body: ChargeBody) => unwrap(() => api.POST('/api/v1/admin/charges', { body }));

export const saveCharge = (id: string, body: ChargeBody & { isActive: boolean }) =>
  unwrap(() => api.PUT('/api/v1/admin/charges/{id}', { params: { path: { id } }, body }));

export const setChargeActive = (id: string, active: boolean) =>
  active
    ? unwrap(() => api.POST('/api/v1/admin/charges/{id}/activate', { params: { path: { id } } }))
    : unwrap(() => api.POST('/api/v1/admin/charges/{id}/deactivate', { params: { path: { id } } }));

export const deleteCharge = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/admin/charges/{id}', { params: { path: { id } } }));

/** The DPS offense code workbook, with the first offense date it applies to when given (yyyy-mm-dd). */
export function importOffenseCodes(file: File, effectiveFrom: string | undefined) {
  const form = new FormData();
  form.append('file', file, file.name);
  if (effectiveFrom) form.append('effectiveFrom', effectiveFrom);
  return postFormWithProgress<OffenseCodeImportResult>('/api/v1/admin/charges/dps-offense-codes', form);
}

/** The Texas UCR Offense Code Table, applied to the catalog's current DPS rows. */
export function importNibrsMapping(file: File) {
  const form = new FormData();
  form.append('file', file, file.name);
  return postFormWithProgress<NibrsMappingImportResult>('/api/v1/admin/charges/dps-nibrs-mapping', form);
}

/**
 * What the agency set for finding a charge (post-MVP item 11): the state's supplied shorthand beside its own, and the
 * charges it moved up. charge.read; each change below needs admin.charges, and the pickers' answers change with it.
 */
export const chargeSearchListQuery = queryOptions({
  queryKey: chargeKeys.searchList,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/admin/charges/search', { signal })),
});

/** A line for these words: the agency's own, or one that replaces or switches off the supplied shorthand of the same words. */
export const addShorthand = (words: string, finds: string[], isEnabled: boolean) =>
  unwrap(() => api.POST('/api/v1/admin/charges/search/shorthands', { body: { words, finds, isEnabled } }));

export const saveShorthand = (id: string, finds: string[], isEnabled: boolean) =>
  unwrap(() =>
    api.PUT('/api/v1/admin/charges/search/shorthands/{id}', { params: { path: { id } }, body: { finds, isEnabled } }),
  );

export const moveChargeUp = (chargeId: string) =>
  unwrap(() => api.POST('/api/v1/admin/charges/search/moved-up', { body: { chargeId } }));

/** Every charge moved up, first place first. */
export const orderMovedUp = (entryIds: string[]) =>
  unwrap(() => api.PUT('/api/v1/admin/charges/search/moved-up', { body: { entryIds } }));

/** One of the agency's lines: a shorthand (a supplied one it changed is back as supplied) or a charge moved up. */
export const removeSearchLine = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/admin/charges/search/{id}', { params: { path: { id } } }));
