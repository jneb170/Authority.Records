// The signed-in user's own settings (roadmap 3.11 PRs 8 and 9a; GET and PUT /api/v1/me/settings): the theme and density used
// on a device where they have chosen nothing, their keyboard shortcuts, the screen they start on, and their lists. A save names only what it
// changes, so it never takes back a change made on another device. Save through `useSaveMySettings`. The shortcuts a screen
// listens for come from /agency/settings (`hotkeys`, layout/shortcuts.ts).
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';
import type { components } from './schema.gen';

export type MySettings = components['schemas']['MySettingsDto'];
export type MySetting = components['schemas']['MySettingDto'];
export type MySettingChange = components['schemas']['MySettingChange'];

/** The settings' keys, as the server's catalog names them. */
export const myThemeKey = 'Theme';
export const myDensityKey = 'Density';
export const myStartingScreenKey = 'StartingScreen';

/** The four shortcuts, in the order the screens list them. */
export const myShortcuts = [
  { key: 'HotkeyNew', label: 'New' },
  { key: 'HotkeyModify', label: 'Modify' },
  { key: 'HotkeySave', label: 'Save' },
  { key: 'HotkeyRelease', label: 'Release' },
] as const;

export const mySettingsQuery = queryOptions({
  queryKey: ['me', 'settings'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/settings', { signal })),
  staleTime: 5 * 60_000,
  // Offline, the read fails at once: a list waits for it before it opens (lists/listSettings.ts), and the default would hold
  // it back, and the list with it, until the browser is online again.
  networkMode: 'always',
});

export const setMySettings = (settings: MySettingChange[]) =>
  unwrap(() => api.PUT('/api/v1/me/settings', { body: { settings } }));

export const mySetting = (mine: MySettings, key: string): MySetting | undefined =>
  mine.settings.find((s) => s.key === key);

/** The value in use for a setting, or null when the server did not list it. */
export const mySettingValue = (mine: MySettings, key: string) => mySetting(mine, key)?.value ?? null;
