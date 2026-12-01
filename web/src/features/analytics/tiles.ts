// How a tile reads (D4, D20) and where it leads. Every tile is a count, so a figure is a whole number, and one there is
// none of is "n/a", never 0. A percent change shows only where the server gives one (an earlier count of 10 or more).
// The link is the standard report that counts the tile the same way, with the server's own parameters (Review "PR 4",
// item 10); features do not import each other, so the URL is built here as the reports route reads it.
import type { components } from '../../api/schema.gen';
import type { AnalyticsTile } from './api';

type Parameters = components['schemas']['ReportParameters'];
type ComparisonValue = components['schemas']['ReportComparisonValue'];

const whole = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });

export const figure = (v: number | null | undefined) => (v === null || v === undefined ? 'n/a' : whole.format(v));

/** "+20.0%", "−5.0%". */
export function change(percent: number): string {
  const sign = percent > 0 ? '+' : percent < 0 ? '−' : '';
  return `${sign}${Math.abs(percent).toFixed(1)}%`;
}

/** "Prior period: 10 (+20.0%)", or "Prior period: 3". */
export function comparison(label: string, c: ComparisonValue): string {
  return `${label}: ${figure(c.value)}${c.percentChange !== null && c.percentChange !== undefined ? ` (${change(c.percentChange)})` : ''}`;
}

/** "offenses" → "offenses", "Offense" → "offenses": the tile's unit in the plural, for "6 incidents". */
export function unitText(tile: AnalyticsTile): string {
  const unit = tile.unit.toLowerCase();
  return tile.value === 1 ? unit : unit.endsWith('s') ? unit : `${unit}s`;
}

/**
 * The search of /reports/standard/$key for a tile's parameters: what differs from the report's defaults, as the
 * reports route's schema reads it (features/reports/reportSearch.ts).
 */
export function reportSearchOf(p: Parameters) {
  const custom = !!p.from && !!p.to;
  const nonEmpty = <T>(xs: readonly T[] | undefined) => (xs && xs.length > 0 ? [...xs] : undefined);
  return {
    period: !custom && p.relative ? p.relative : undefined,
    from: custom ? (p.from ?? undefined) : undefined,
    to: custom ? (p.to ?? undefined) : undefined,
    compare: p.comparison && p.comparison !== 'None' ? p.comparison : undefined,
    rows: p.rows ?? undefined,
    columns: p.columns ?? undefined,
    measure: p.measure ?? undefined,
    split: p.split ?? undefined,
    basis: p.dateBasis ?? undefined,
    grouping: p.grouping ?? undefined,
    areas: nonEmpty(p.areas),
    units: nonEmpty(p.owningUnitIds),
    codes: nonEmpty(p.codes),
  };
}
