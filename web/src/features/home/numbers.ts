// The agency's numbers on the home page (Documents/specs/web-home.md, "The agency's numbers"): the counts of the last 28
// days against the same days last year, the offenses of the last twelve months month by month against the twelve before,
// and which offenses they were. Both reads are the reports' own (roadmap 1.21): GET /analytics/summary and a run of the
// standard report "Offenses by period and area", so every figure is a defined measure counted over the records the reader
// may open (D10), a record type they cannot read is absent (D11), and each read is audited as a Report naming no record
// (D30). Home adds no counting of its own: what is here only picks and shapes what those two answers hold.
//
// Each read writes an audit row, so neither is sent on window focus or on every return to home: an answer is kept for
// ten minutes, and "Refresh" reads both again.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type AnalyticsSummary = components['schemas']['AnalyticsSummaryDto'];
export type AnalyticsTile = components['schemas']['AnalyticsTile'];
export type ReportResult = components['schemas']['ReportResult'];
export type ReportParameters = components['schemas']['ReportParameters'];
type ReportCell = components['schemas']['ReportCell'];

/** The standard report the trend and the mix are a run of (StandardReports.Offenses). */
export const offensesReport = 'offenses-by-period-and-area';

/** The period of the tiles: 28 days, so every weekday counts four times and a holiday week does not swing them. */
export const tilesPeriod = 'Last28Days' as const;

const kept = {
  staleTime: 10 * 60_000,
  gcTime: 30 * 60_000,
  refetchOnWindowFocus: false,
  retry: false,
} as const;

export const homeNumbersKeys = {
  all: ['home', 'numbers'] as const,
  tiles: ['home', 'numbers', 'tiles'] as const,
  offenses: (from: string, to: string) => ['home', 'numbers', 'offenses', from, to] as const,
};

/** The counts of the last 28 days, each with the same days last year (reports.run). */
export const homeTilesQuery = queryOptions({
  queryKey: homeNumbersKeys.tiles,
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/analytics/summary', { signal, params: { query: { period: tilesPeriod } } })),
  ...kept,
});

/** What the offenses run is asked: each offense by month over the period, with the same months a year earlier. */
export const offensesParameters = (from: string, to: string): ReportParameters => ({
  from,
  to,
  grouping: 'Month',
  comparison: 'SamePeriodLastYear',
  rows: 'code',
  columns: 'period',
  areas: [],
  owningUnitIds: [],
  codes: [],
});

/** The Group A offenses of the period, offense by month (reports.run with incident.read). */
export const homeOffensesQuery = (from: string, to: string) =>
  queryOptions({
    queryKey: homeNumbersKeys.offenses(from, to),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/reports/standard/{key}/run', {
          signal,
          params: { path: { key: offensesReport } },
          body: offensesParameters(from, to),
        }),
      ),
    ...kept,
  });

/** Today in the agency's zone, as the reports read a date ("2026-12-27"); null for a zone the browser does not know. */
export function agencyToday(timeZone: string | undefined, now: Date = new Date()): string | null {
  if (!timeZone) return null;
  try {
    const parts = new Intl.DateTimeFormat('en-US', {
      timeZone,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
    }).formatToParts(now);
    const part = (type: string) => parts.find((p) => p.type === type)?.value ?? '';
    const date = `${part('year')}-${part('month')}-${part('day')}`;
    return /^\d{4}-\d{2}-\d{2}$/.test(date) ? date : null;
  } catch {
    return null;
  }
}

/** The twelve months ending today: from the first of the month eleven months back, so the chart has twelve points. */
export function lastTwelveMonths(today: string): { from: string; to: string } {
  const year = Number(today.slice(0, 4));
  const month = Number(today.slice(5, 7));
  const back = month - 11;
  const fromYear = back < 1 ? year - 1 : year;
  const fromMonth = back < 1 ? back + 12 : back;
  return { from: `${fromYear}-${String(fromMonth).padStart(2, '0')}-01`, to: today };
}

const whole = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });

/** A count as it reads; one there is none of is "n/a", never 0 (D11). */
export const figure = (v: number | null | undefined) => (v === null || v === undefined ? 'n/a' : whole.format(v));

/** How a figure stands against the same period last year. */
export interface AgainstLastYear {
  /** "Up 12.5% from 40 last year", "Down 5.0% from 20 last year", "Same as last year", "3 last year". */
  text: string;
  direction: 'up' | 'down' | 'same' | null;
}

/**
 * The comparison in words. A percent change is shown only where the server gives one (an earlier count of 10 or more,
 * D4); under that the earlier figure stands alone, since "up 200%" of one report says nothing.
 */
export function againstLastYear(
  value: number | null | undefined,
  earlier: { value?: number | null; percentChange?: number | null } | null | undefined,
): AgainstLastYear | null {
  if (!earlier || earlier.value === null || earlier.value === undefined) return null;
  const was = figure(earlier.value);
  const percent = earlier.percentChange;
  if (percent === null || percent === undefined || value === null || value === undefined)
    return { text: `${was} last year`, direction: null };
  if (percent === 0) return { text: 'Same as last year', direction: 'same' };
  return {
    text: `${percent > 0 ? 'Up' : 'Down'} ${Math.abs(percent).toFixed(1)}% from ${was} last year`,
    direction: percent > 0 ? 'up' : 'down',
  };
}

export interface HomeTile {
  key: string;
  title: string;
  figure: string;
  against: AgainstLastYear | null;
  /** A count at the time of reading (open cases), which has no period and so no comparison. */
  now: boolean;
  report: AnalyticsTile['report'];
}

/** The tiles home shows, in its order, by the summary's keys; one the reader's answer lacks (D11) is left out. */
const shownTiles: { key: string; title: string }[] = [
  { key: 'incidents-entered', title: 'Incidents entered' },
  { key: 'offenses-violent', title: 'Violent offenses' },
  { key: 'offenses-property', title: 'Property offenses' },
  { key: 'arrests', title: 'Arrests' },
  { key: 'citations', title: 'Citations issued' },
  { key: 'cases-open', title: 'Open cases' },
];

export function homeTiles(summary: AnalyticsSummary): HomeTile[] {
  const byKey = new Map(summary.tiles.map((t) => [t.key, t]));
  return shownTiles.flatMap(({ key, title }) => {
    const tile = byKey.get(key);
    if (!tile) return [];
    return [
      {
        key,
        title,
        figure: figure(tile.value),
        against: againstLastYear(tile.value, tile.samePeriodLastYear),
        now: !tile.priorPeriod && !tile.samePeriodLastYear,
        report: tile.report,
      },
    ];
  });
}

export interface TrendPoint {
  key: string;
  /** "Dec 2026". */
  label: string;
  value: number | null;
  text: string;
  earlier: { value: number | null; text: string };
}

const shortMonth = (label: string) => {
  // The server names a month "December 2026"; the chart's ends and tooltip have room for "Dec 2026".
  const m = /^([A-Za-z]{3})[a-z]*\s+(\d{4})$/.exec(label);
  return m ? `${m[1]} ${m[2]}` : label;
};

/** Whether a date ("2026-12-31") is the last day of its month. */
const endsAMonth = (date: string) => {
  const [year, month, day] = date.split('-').map(Number);
  return new Date(Date.UTC(year ?? 0, month ?? 0, 0)).getUTCDate() === day;
};

const cellOf = (cells: readonly ReportCell[] | undefined, column: string) => cells?.find((c) => c.column === column);

/** The column key of a period table's total (ReportTable.TotalColumn). */
const totalColumn = 'total';

/**
 * The trend: the total of each month, with the same month a year earlier. The earlier line starts at the first month
 * that counted anything: an agency in its first year on the system has no records from before it, and a year of zeros
 * would read as a year without crime. The last month says "so far" until the period (`to`) reaches its end: a few days
 * beside eleven whole months would otherwise read as a fall. Its earlier figure is of the same days (the server's).
 */
export function trendOf(result: ReportResult, to: string): TrendPoint[] {
  const months = (result.columns ?? []).filter((c) => c.key !== totalColumn);
  const partial = !endsAMonth(to);
  const points = months.map((month, i) => {
    const cell = cellOf(result.total?.cells, month.key);
    const value = cell?.value ?? null;
    const before = cell?.samePeriodLastYear?.value ?? null;
    return {
      key: month.key,
      label: `${shortMonth(month.label)}${partial && i === months.length - 1 ? ' so far' : ''}`,
      value,
      text: figure(value),
      earlier: { value: before, text: figure(before) },
    };
  });
  const first = points.findIndex((p) => (p.earlier.value ?? 0) > 0);
  return points.map((p, i) => (first < 0 || i < first ? { ...p, earlier: { value: null, text: 'n/a' } } : p));
}

/** The fewest months of the earlier year that make a line worth reading against this one: half the year. */
const earlierMonths = 6;

/**
 * Whether the trend has an earlier year to set this one against: at least half of it. A month or two of an agency's
 * first weeks on the system is no line worth reading.
 */
export const hasEarlier = (points: readonly TrendPoint[]) =>
  points.filter((p) => p.earlier.value !== null).length >= earlierMonths;

/** Whether every month of the earlier year has a figure: a part of a year is no total to compare a whole one with. */
export const hasWholeEarlier = (points: readonly TrendPoint[]) =>
  points.length > 0 && points.every((p) => p.earlier.value !== null);

export interface MixItem {
  key: string;
  label: string;
  value: number;
  text: string;
}

/**
 * The offense mix: the offenses of the period by how many there were, the most first, the first `top` each on its own
 * bar and the rest together as "All other offenses", so the bars add up to the period's total.
 */
export function mixOf(result: ReportResult, top = 5): MixItem[] {
  const counted = (result.rows ?? [])
    .map((r) => ({ key: r.key, label: r.label, value: cellOf(r.cells, totalColumn)?.value ?? 0 }))
    .filter((r) => r.value > 0)
    .sort((a, b) => b.value - a.value || a.label.localeCompare(b.label));
  const shown = counted.slice(0, top);
  const rest = counted.slice(top).reduce((sum, r) => sum + r.value, 0);
  return [
    ...shown,
    ...(rest > 0 ? [{ key: 'other', label: `All other offenses (${counted.length - top})`, value: rest }] : []),
  ].map((r) => ({ ...r, text: figure(r.value) }));
}

/** The period's total, with last year's. */
export function totalOf(result: ReportResult): { figure: string; against: AgainstLastYear | null } {
  const cell = cellOf(result.total?.cells, totalColumn);
  return { figure: figure(cell?.value), against: againstLastYear(cell?.value, cell?.samePeriodLastYear) };
}
