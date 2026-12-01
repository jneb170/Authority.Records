// The analytics page over /api/v1 (roadmap 1.21, D20 and D21; Modules.Records.UI/Api/ReportApiEndpoints.cs): the tiles,
// each a defined measure with its comparisons and the standard report that counts it, and the activity map's points.
// Both are audited (the tiles as a Report, the map as a List naming every record mapped), so neither is fetched again
// on window focus, on mount while cached, or on a timer: the user asks again with "Refresh" or a new period or window.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type AnalyticsSummary = components['schemas']['AnalyticsSummaryDto'];
export type AnalyticsTile = components['schemas']['AnalyticsTile'];
export type AnalyticsMap = components['schemas']['AnalyticsMapDto'];
export type AnalyticsMapMarker = components['schemas']['AnalyticsMapMarker'];
export type AnalyticsMapWindow = components['schemas']['AnalyticsMapWindow'];
export type AnalyticsPeriod = NonNullable<components['schemas']['ReportRelativePeriod']>;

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
  });
