// The jurisdiction's Google Maps browser key and the agency's map start point, shared by every screen with a map (the
// location's map, the analytics page's activity map). Features do not import each other, so it lives here.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../api/client';

/**
 * The jurisdiction's Google Maps browser key (null when it has none) and the agency's map start point
 * (GET /api/v1/locations/map-settings, location.read). Served only to location readers, unlike /agency/settings.
 */
export const mapSettingsQuery = queryOptions({
  // Not under locationKeys.all: saving or locking a location must not refetch the map settings.
  queryKey: ['map-settings'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/locations/map-settings', { signal })),
  staleTime: 10 * 60_000,
});
