// The analytics page's choices as URL search parameters: the tiles' period (D20: 7 days by default, 28 days, month to
// date or year to date), the map's window (D21: 24 hours, or 7, 28 or 90 days, 7 by default) and the map list's page and page size.
// Every value is optional and a bad one falls back to its default.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { AnalyticsMapWindow, AnalyticsPeriod } from './api';

export const periods = [
  'Last7Days',
  'Last28Days',
  'MonthToDate',
  'YearToDate',
] as const satisfies readonly AnalyticsPeriod[];
export const windows = [
  'Last24Hours',
  'Last7Days',
  'Last28Days',
  'Last90Days',
] as const satisfies readonly AnalyticsMapWindow[];

export const periodLabels: Record<AnalyticsPeriod, string> = {
  Last7Days: 'Last 7 days',
  Last28Days: 'Last 28 days',
  MonthToDate: 'Month to date',
  YearToDate: 'Year to date',
};

export const windowLabels: Record<AnalyticsMapWindow, string> = {
  Last24Hours: 'Last 24 hours',
  Last7Days: 'Last 7 days',
  Last28Days: 'Last 28 days',
  Last90Days: 'Last 90 days',
};

export const analyticsSearch = z.object({
  period: z.enum(periods).optional().catch(undefined),
  window: z.enum(windows).optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type AnalyticsSearch = z.infer<typeof analyticsSearch>;
