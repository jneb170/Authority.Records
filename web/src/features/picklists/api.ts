// The agency's picklists as an administrator keeps them (classic retirement B5; Modules.Records.UI/Api/PicklistAdminApiEndpoints.cs):
// the picklist types with their names, groups and NCIC tables, one list's items with the inactive ones, adding an item,
// changing its label and place, switching it off and on, the required setting, adding the default items it lacks and
// loading the NCIC table. Every change
// needs admin.picklists (the NCIC table admin.code-tables); the reads need picklist.read, as the pickers' do.
//
// The keys sit under the pickers' ['picklists'] (api/lookups.ts and the record areas' own copies), so a change here
// invalidates that root and every picker reads the list afresh: a switched-off item leaves them, a new one joins.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type PicklistList = components['schemas']['PicklistListDto'];
export type PicklistItem = components['schemas']['PicklistItemDto'];
export type PicklistRegion = components['schemas']['AgencyRegionPicklistDto'];
export type NcicImportResult = components['schemas']['NcicCodeTableImportResult'];

export const picklistKeys = {
  /** Everything about picklists, the pickers' lists included. */
  root: ['picklists'] as const,
  lists: ['picklists', 'admin', 'lists'] as const,
  items: (type: string) => ['picklists', 'admin', 'items', type] as const,
  region: (type: string) => ['picklists', 'admin', 'region', type] as const,
  /** The pickers' key for the same read (features/arrests/api.ts), so one answer serves both. */
  setting: (type: string) => ['picklists', type, 'setting'] as const,
};

/** Every picklist type, in group order and then by name, and which of them the region publishes or has locked. */
export const picklistListsQuery = queryOptions({
  queryKey: picklistKeys.lists,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/admin/picklists', { signal })),
});

/** Every item in one list, inactive ones included, in display order. */
export const picklistItemsQuery = (type: string) =>
  queryOptions({
    queryKey: picklistKeys.items(type),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/admin/picklists/{type}/items', { signal, params: { path: { type } } })),
  });

/** What the agency's region gave the list, and whether it is locked (roadmap 3.11, D31). */
export const picklistRegionQuery = (type: string) =>
  queryOptions({
    queryKey: picklistKeys.region(type),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/admin/picklists/{type}/region', { signal, params: { path: { type } } })),
  });

/** Whether the record pages require a value from this list. */
export const picklistSettingQuery = (type: string) =>
  queryOptions({
    queryKey: picklistKeys.setting(type),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/picklists/{type}/setting', { signal, params: { path: { type } } })),
  });

export const addPicklistItem = (type: string, body: { value: string; label: string; sortOrder: number }) =>
  unwrap(() => api.POST('/api/v1/admin/picklists/{type}/items', { params: { path: { type } }, body }));

export const updatePicklistItem = (id: string, body: { label: string; sortOrder: number }) =>
  unwrap(() => api.PUT('/api/v1/admin/picklist-items/{id}', { params: { path: { id } }, body }));

export const setPicklistItemActive = (id: string, active: boolean) =>
  active
    ? unwrap(() => api.POST('/api/v1/admin/picklist-items/{id}/activate', { params: { path: { id } } }))
    : unwrap(() => api.POST('/api/v1/admin/picklist-items/{id}/deactivate', { params: { path: { id } } }));

export const setPicklistRequired = (type: string, isRequired: boolean) =>
  unwrap(() => api.PUT('/api/v1/admin/picklists/{type}/setting', { params: { path: { type } }, body: { isRequired } }));

export const importNcicTable = (type: string) =>
  unwrap(() => api.POST('/api/v1/admin/picklists/{type}/ncic-import', { params: { path: { type } } }));

/** Adds the default items the list lacks (its missingDefaults), and answers those it added. */
export const addMissingDefaults = (type: string) =>
  unwrap(() => api.POST('/api/v1/admin/picklists/{type}/missing-defaults', { params: { path: { type } } }));
