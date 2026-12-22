// The region's own settings (roadmap 3.11, PR 6; Modules.Records.UI/Api/RegionApiEndpoints.cs): what every agency of the
// region starts from, and what is locked. All of it needs the jurisdiction-level jurisdiction.settings; the region is the
// signed-in user's, so no request names one.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { agencySettingsQuery } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import { mySettingsQuery } from '../../api/mySettings';
import type { components } from '../../api/schema.gen';

export type RegionSetting = components['schemas']['RegionSettingDto'];
export type RegionAgency = components['schemas']['RegionAgencyDto'];
export type RegionSettingEffect = components['schemas']['RegionSettingEffectDto'];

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
