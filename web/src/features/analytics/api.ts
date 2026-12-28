// The analytics page over /api/v1 (roadmap 1.21, D20 and D21; Modules.Records.UI/Api/ReportApiEndpoints.cs): the tiles,
// each a defined measure with its comparisons and the standard report that counts it, and the activity map's points.
// Both are audited (the tiles as a Report, the map as a List naming every record mapped), so neither is fetched again
// on window focus, on mount while cached, or on a timer: the user asks again with "Refresh" or a new period or window.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type AnalyticsSummary = components['schemas']['AnalyticsSummaryDto'];
export type AnalyticsTile = components['schemas']['AnalyticsTile'];
export type AnalyticsMap = components['schemas']['AnalyticsMapDto'];
export type AnalyticsMapMarker = components['schemas']['AnalyticsMapMarker'];
export type AnalyticsHotSpots = components['schemas']['AnalyticsHotSpotsDto'];
export type HotSpotCell = components['schemas']['HotSpotCell'];
export type AnalyticsMapWindow = components['schemas']['AnalyticsMapWindow'];
export type AnalyticsPeriod = components['schemas']['ReportRelativePeriod'];

const askedFor = {
  staleTime: Infinity,
  refetchOnWindowFocus: false,
  refetchOnMount: false,
  retry: false,
} as const;

export const analyticsKeys = {
  all: ['analytics'] as const,
  summary: (period: AnalyticsPeriod) => ['analytics', 'summary', period] as const,
  map: (window: AnalyticsMapWindow) => ['analytics', 'map', window] as const,
  allHotSpots: ['analytics', 'hot-spots'] as const,
  hotSpots: (includeArrests: boolean, includeCitations: boolean) =>
    ['analytics', 'hot-spots', includeArrests, includeCitations] as const,
};

export const analyticsSummaryQuery = (period: AnalyticsPeriod) =>
  queryOptions({
    queryKey: analyticsKeys.summary(period),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/analytics/summary', { signal, params: { query: { period } } })),
    ...askedFor,
  });

export const analyticsMapQuery = (window: AnalyticsMapWindow) =>
  queryOptions({
    queryKey: analyticsKeys.map(window),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/analytics/map', { signal, params: { query: { window } } })),
    ...askedFor,
    // The map and its list stay, marked busy, while another window's records are read, so an open map stays open
    // and refits to the new window once it comes.
    placeholderData: keepPreviousData,
  });

/**
 * The map's hot-spot layer (roadmap 2.8): counts of the records the reader may open, in squares of the agency's size,
 * of incidents, and of arrests and citations when asked for (they are police-initiated), with the squares under the
 * agency's minimum left out by the server. Audited as a Report, so, like the others, it is read
 * only when the heat map is switched on and again when the user asks.
 */
export const analyticsHotSpotsQuery = (enabled: boolean, includeArrests = false, includeCitations = false) =>
  queryOptions({
    queryKey: analyticsKeys.hotSpots(includeArrests, includeCitations),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/analytics/hot-spots', {
          signal,
          params: { query: { includeArrests, includeCitations } },
        }),
      ),
    enabled,
    ...askedFor,
    // The squares stay, marked busy, while arrests or citations are counted with them, so the numbers are seen to grow in
    // place rather than the map emptying first.
    placeholderData: keepPreviousData,
  });
