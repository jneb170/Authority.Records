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

export function useAgencySettings() {
  return useQuery(agencySettingsQuery);
}
