// The signed-in user's own keyboard shortcuts (roadmap 5.3; GET and PUT /api/v1/me/hotkeys). The agency's shortcuts are the
// defaults; a user overrides any of the four for themselves and resets it to the agency's. What applies to the user is what
// /agency/settings reports as `hotkeys`, which every screen binds through `useShortcuts`.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { agencySettingsQuery } from '../../api/agency';
import type { QueryClient } from '@tanstack/react-query';

export type MyHotkeys = components['schemas']['MyHotkeysDto'];
export type SetMyHotkeysRequest = components['schemas']['SetMyHotkeysRequest'];

/** The four actions, in the order the screen lists them, with the property each has in the API. */
export const hotkeyActions = [
  { key: 'new', label: 'New', field: 'New' },
  { key: 'modify', label: 'Modify', field: 'Modify' },
  { key: 'save', label: 'Save', field: 'Save' },
  { key: 'release', label: 'Release', field: 'Release' },
] as const;

export const myHotkeysQuery = queryOptions({
  queryKey: ['me', 'hotkeys'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/hotkeys', { signal })),
});

export const setMyHotkeys = (body: SetMyHotkeysRequest) => unwrap(() => api.PUT('/api/v1/me/hotkeys', { body }));

/** After a change, every screen's shortcuts come from the agency settings again. */
export const refreshHotkeys = (client: QueryClient) =>
  Promise.all([
    client.invalidateQueries({ queryKey: myHotkeysQuery.queryKey }),
    client.invalidateQueries({ queryKey: agencySettingsQuery.queryKey }),
  ]);
