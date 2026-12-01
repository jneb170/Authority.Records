// How a figure reads (spec D4, D11; Review "PR 4", item 6): a count in whole numbers, a rate as a percentage of its
// fraction (0.25 is 25%), a median or 90th percentile in days, and a figure there is none of as "n/a", never 0. A percent
// change shows only where the server gives one (an earlier count of 10 or more).
import type { MeasureKind, ReportComparisonValue, ReportMeasure } from './api';

const whole = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
const oneDecimal = new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 });

/** A figure as it reads in the table and the chart: "12", "25.0%", "4.5 days", or "n/a". */
export function formatFigure(value: number | null | undefined, kind: MeasureKind | undefined): string {
  if (value === null || value === undefined) return 'n/a';
  switch (kind) {
    case 'Rate':
      return `${(value * 100).toFixed(1)}%`;
    case 'Median':
    case 'Percentile90':
      return `${oneDecimal.format(value)} ${value === 1 ? 'day' : 'days'}`;
    default:
      return whole.format(value);
  }
}

/** "+20.0%", "−5.0%", "0.0%" for a percent change the server gave as a percentage. */
export function formatChange(percent: number): string {
  const sign = percent > 0 ? '+' : percent < 0 ? '−' : '';
  return `${sign}${Math.abs(percent).toFixed(1)}%`;
}

/** "Prior: 10 (+20.0%)", or "Prior: 3" where there is no percent change. */
export function formatComparison(label: string, c: ReportComparisonValue, kind: MeasureKind | undefined): string {
  const change = c.percentChange !== null && c.percentChange !== undefined ? ` (${formatChange(c.percentChange)})` : '';
  return `${label}: ${formatFigure(c.value, kind)}${change}`;
}

/** The kind of each measure in the catalog, by key. */
export function measureKinds(measures: readonly ReportMeasure[] | undefined): Map<string, MeasureKind> {
  return new Map((measures ?? []).map((m) => [m.key, m.kind]));
}

/**
 * Whether a figure lists the records behind it (D19): a count above 0, or a median or 90th percentile of something
 * counted (each row with its value). A rate lists its two counts instead (`ReportCellPart`), and a zero lists nothing.
 */
export function drillsDown(kind: MeasureKind | undefined, value: number | null | undefined): boolean {
  if (kind === 'Count' || kind === 'DistinctCount') return (value ?? 0) > 0;
  if (kind === 'Median' || kind === 'Percentile90') return value !== null && value !== undefined;
  return false;
}

/** "Jan 1, 2026" for an agency-local date ("2026-01-01"). */
export function formatDate(value: string | null | undefined): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(value ?? '');
  if (!m) return value ?? '';
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  return `${months[Number(m[2]) - 1]} ${Number(m[3])}, ${m[1]}`;
}

/** "Jan 1, 2026 to Dec 1, 2026", or the one date. */
export function formatPeriod(from: string, to: string): string {
  return from === to ? formatDate(from) : `${formatDate(from)} to ${formatDate(to)}`;
}
