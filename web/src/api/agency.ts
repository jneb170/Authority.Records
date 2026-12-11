// The signed-in user's agency settings (GET /api/v1/agency/settings): time zone and time entry, lock timeouts,
// required incident fields, keyboard shortcuts. Each is the agency's value or its default; never hard-code one.
import { queryOptions, useQuery } from '@tanstack/react-query';
import { api, unwrap } from './client';
import type { components } from './schema.gen';

export type AgencySettings = components['schemas']['ClientSettingsDto'];

export const agencySettingsQuery = queryOptions({
  queryKey: ['agency', 'settings'],
  queryFn: () => unwrap(() => api.GET('/api/v1/agency/settings')),
  staleTime: 5 * 60_000,
});

/**
 * The settings, read when `enabled` (by default). The shell passes `enabled: false` for a session that works in no agency
 * (`worksInAgency`, layout/noAgency.ts), which the server refuses the read (classic B0, D10) or answers with no agency's
 * defaults: nothing is asked, and `data` is undefined unless the cache already holds it. A screen leaves it on, and shows
 * the refusal if one comes.
 */
export function useAgencySettings({ enabled = true }: { enabled?: boolean } = {}) {
  return useQuery({ ...agencySettingsQuery, enabled });
}
