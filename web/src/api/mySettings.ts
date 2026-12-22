// The signed-in user's own settings (roadmap 3.11 PR 8; GET and PUT /api/v1/me/settings): the theme and density used on a
// device where they have chosen nothing. A save names only what it changes, so it never takes back a change made on
// another device. Keyboard shortcuts are kept apart (features/hotkeys/api.ts).
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';
import type { components } from './schema.gen';

export type MySettings = components['schemas']['MySettingsDto'];
export type MySettingChange = components['schemas']['MySettingChange'];

/** The settings' keys, as the server's catalog names them. */
export const myThemeKey = 'Theme';
export const myDensityKey = 'Density';

export const mySettingsQuery = queryOptions({
  queryKey: ['me', 'settings'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/settings', { signal })),
  staleTime: 5 * 60_000,
});

export const setMySettings = (settings: MySettingChange[]) =>
  unwrap(() => api.PUT('/api/v1/me/settings', { body: { settings } }));

/** The value in use for a setting, or null when the server did not list it. */
export const mySettingValue = (mine: MySettings, key: string) =>
  mine.settings.find((s) => s.key === key)?.value ?? null;
