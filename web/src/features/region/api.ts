// The region's own settings (roadmap 3.11, PR 6; Modules.Records.UI/Api/RegionApiEndpoints.cs): what every agency of the
// region starts from, and what is locked. All of it needs the jurisdiction-level jurisdiction.settings; the region is the
// signed-in user's, so no request names one.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { agencySettingsQuery } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import { mySettingsQuery } from '../../api/mySettings';
import { narrativeTemplatesRoot } from '../../api/narrativeTemplates';
import type { components } from '../../api/schema.gen';

export type RegionSetting = components['schemas']['RegionSettingDto'];
export type RegionAgency = components['schemas']['RegionAgencyDto'];
export type RegionSettingEffect = components['schemas']['RegionSettingEffectDto'];

export type RegionPicklistSummary = components['schemas']['RegionPicklistSummaryDto'];
export type RegionPicklist = components['schemas']['RegionPicklistDto'];
export type RegionPicklistItem = components['schemas']['RegionPicklistItemDto'];
export type RegionPicklistAgency = components['schemas']['RegionPicklistAgencyDto'];
export type RegionPicklistEffect = components['schemas']['RegionPicklistEffect'];

export const regionSettingsQuery = queryOptions({
  queryKey: ['region', 'settings'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/region/settings', { signal })),
});

/** The lock is always said: the server refuses a request that leaves it out, so nobody lifts one by accident. */
export const setRegionSetting = (key: string, value: string, locked: boolean) =>
  unwrap(() => api.PUT('/api/v1/region/settings/{key}', { params: { path: { key } }, body: { value, locked } }));

export const resetRegionSetting = (key: string) =>
  unwrap(() => api.DELETE('/api/v1/region/settings/{key}', { params: { path: { key } } }));

/** Whose own value a change would stop or bring back, changing nothing. No value previews taking the region's away. */
export const previewRegionSetting = (key: string, change: { value: string; locked: boolean } | undefined) =>
  unwrap(() =>
    api.POST('/api/v1/region/settings/{key}/preview', {
      params: { path: { key } },
      body: { value: change?.value ?? null, locked: change?.locked ?? null },
    }),
  );

/** After a change: this page, what the agency the administrator works in now uses, and what is left of their own shortcuts. */
export const refreshRegionSettings = (client: QueryClient) =>
  Promise.all([
    client.invalidateQueries({ queryKey: regionSettingsQuery.queryKey }),
    client.invalidateQueries({ queryKey: agencySettingsQuery.queryKey }),
    client.invalidateQueries({ queryKey: mySettingsQuery.queryKey }),
  ]);

// The picklists the region publishes to its agencies (roadmap 3.11, PR 12, D31).

export const regionPicklistKeys = {
  root: ['region', 'picklists'] as const,
  list: (type: string) => ['region', 'picklists', type] as const,
};

export const regionPicklistsQuery = queryOptions({
  queryKey: [...regionPicklistKeys.root, 'all'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/region/picklists', { signal })),
});

export const regionPicklistQuery = (type: string) =>
  queryOptions({
    queryKey: regionPicklistKeys.list(type),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/region/picklists/{type}', { signal, params: { path: { type } } })),
  });

const sent = (items: RegionPicklistItem[]) => items.map(({ value, label, isActive }) => ({ value, label, isActive }));

/** What publishing the list would do to each agency's own, changing nothing; no list, what withdrawing it would. */
export const previewRegionPicklist = (
  type: string,
  change: { items: RegionPicklistItem[]; locked: boolean } | undefined,
) =>
  unwrap(() =>
    api.POST('/api/v1/region/picklists/{type}/preview', {
      params: { path: { type } },
      body: { items: change ? sent(change.items) : null, locked: change?.locked ?? null },
    }),
  );

/** The edition is the one the list was read at: the server refuses a publish made from an older one. */
export const publishRegionPicklist = (type: string, items: RegionPicklistItem[], locked: boolean, edition: number) =>
  unwrap(() =>
    api.PUT('/api/v1/region/picklists/{type}', {
      params: { path: { type } },
      body: { items: sent(items), locked, edition },
    }),
  );

export const withdrawRegionPicklist = (type: string, edition: number) =>
  unwrap(() => api.DELETE('/api/v1/region/picklists/{type}', { params: { path: { type }, query: { edition } } }));

/** After a publish: the region's lists, and every picklist of the agency the administrator works in. */
export const refreshRegionPicklists = (client: QueryClient) =>
  Promise.all([
    client.invalidateQueries({ queryKey: regionPicklistKeys.root }),
    client.invalidateQueries({ queryKey: ['picklists'] }),
  ]);

export type RegionNarrativeTemplate = components['schemas']['RegionNarrativeTemplateDto'];
type SaveTemplateRequest = components['schemas']['SaveTemplateRequest'];

/** The templates the region gives its agencies (roadmap 3.11, D32), off ones too, with the agencies that hide each. */
export const regionNarrativeTemplatesQuery = queryOptions({
  queryKey: [...narrativeTemplatesRoot, 'region'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/region/narrative-templates', { signal })),
});

export const createRegionNarrativeTemplate = (body: SaveTemplateRequest) =>
  unwrap(() => api.POST('/api/v1/region/narrative-templates', { body }));

export const updateRegionNarrativeTemplate = (id: string, body: SaveTemplateRequest) =>
  unwrap(() => api.PUT('/api/v1/region/narrative-templates/{id}', { params: { path: { id } }, body }));

export const setRegionNarrativeTemplateActive = (id: string, isActive: boolean) =>
  unwrap(() =>
    api.PUT('/api/v1/region/narrative-templates/{id}/active', { params: { path: { id } }, body: { isActive } }),
  );
