// What the analytics page's charts ask and how each answer becomes a chart (Documents/specs/1.21-reports.md, "As built:
// the analytics page's charts"). Every chart is a run of a standard report (roadmap 1.21), so each figure is that
// report's defined measure, counted over the records the reader may open (D10), a record type they cannot read is
// absent (D11), and each run is audited as a Report naming no record (D30). The page adds no counting of its own and no
// request of its own: what is here picks the parameters and shapes the answers. The offenses of the year, by month and
// by offense, are the run the home page makes (features/home/numbers.ts), shaped by its functions, so the two pages
// show the same line and the same bars and read them once between them.
import { mostLabels } from '../geofile/BoundaryDrawing';
import type { BarItem } from '../reports/BarChart';
import type { components } from '../../api/schema.gen';
import type { AnalyticsPeriod } from './api';

export type ReportResult = components['schemas']['ReportResult'];
export type ReportParameters = components['schemas']['ReportParameters'];
type ReportCell = components['schemas']['ReportCell'];
type AreaLayer = components['schemas']['AreaLayerDto'];

/** The standard reports the charts are runs of (StandardReports). */
export const reports = {
  offenses: 'offenses-by-period-and-area',
  arrests: 'arrests-by-charge',
  cases: 'case-workload',
  clearance: 'clearance',
} as const;

const everything = { areas: [], owningUnitIds: [], codes: [] };

/** A layer as a report's choice of rows (ReportAreaLayer.KeyOf: "layer:" and the id without its dashes). */
export const layerRows = (layerId: string) => `layer:${layerId.replaceAll('-', '').toLowerCase()}`;

/** The layer the page counts by first: the agency's beats where it has them, else its first layer by name. */
export const firstLayer = <T extends Pick<AreaLayer, 'kind'>>(layers: readonly T[]): T | undefined =>
  layers.find((l) => l.kind === 'Beat') ?? layers[0];

/** The offenses of the page's period by area of a layer, with the same period last year. */
export const areaParameters = (period: AnalyticsPeriod, layerId: string): ReportParameters => ({
  ...everything,
  relative: period,
  comparison: 'SamePeriodLastYear',
  rows: layerRows(layerId),
  columns: 'none',
});

/** The arrests of the twelve months by most serious charge and month, with the same months a year earlier. */
export const arrestsParameters = (from: string, to: string): ReportParameters => ({
  ...everything,
  from,
  to,
  grouping: 'Month',
  comparison: 'SamePeriodLastYear',
  rows: 'charge',
  columns: 'period',
});

/** The offenses of the twelve months by FBI category, with how many were cleared. */
export const clearanceParameters = (from: string, to: string): ReportParameters => ({
  ...everything,
  from,
  to,
  rows: 'category',
  columns: 'none',
});

/** The open cases by assigned unit and age. The report asks a period and counts the cases open now. */
export const casesParameters = (from: string, to: string): ReportParameters => ({
  ...everything,
  from,
  to,
  rows: 'unit',
  columns: 'age-band',
});

const whole = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
const count = (v: number) => whole.format(v);

/** The column key of a table's total (ReportTable.TotalColumn). */
const totalColumn = 'total';

/** A row's figure of a measure: its total where the table has columns, else its one cell. */
const cellOf = (cells: readonly ReportCell[] | undefined, measure?: string, column?: string) =>
  cells?.find(
    (c) =>
      (measure === undefined || c.measure === measure) &&
      (column === undefined
        ? c.column === null || c.column === undefined || c.column === totalColumn
        : c.column === column),
  );

/** The row of the records the background job has not placed in an area yet (ReportAreaRows.NotPlaced). */
const notPlacedRow = 'not-placed';

/**
 * The rows of a report by a layer's areas that are no area: outside them all, at a place with no coordinates, not
 * worked out yet, at a location the reader cannot read, and with no location (ReportAreaRows, ReportLabels). An area's
 * key is its code in capitals, so none of these can be one.
 */
const rowsOfNoArea: ReadonlySet<string> = new Set(['outside', 'no-coordinates', notPlacedRow, 'unreadable', 'none']);

/** An area's code as the reports key it: in capitals, where its boundary keeps the code as it was loaded. */
export const areaRowKey = (code: string) => code.toUpperCase();

/** An area's heading as the reports write it (ReportAreaLayers.Heading): the name alone where it says the code. */
export const areaHeading = (code: string, name: string) => {
  const says = (word: string) => word.toLowerCase() === code.toLowerCase();
  return says(name) || name.split(/[^\p{L}\p{N}]+/u).some(says) ? name : `${code} (${name})`;
};

export interface AreaCount {
  /** The area's key in the report: its code in capitals. */
  code: string;
  /** "12 (Park Blvd east)", as the report names it. */
  label: string;
  value: number;
  /** The same period last year; null where the report gives none. */
  earlier: number | null;
}

export interface AreaCounts {
  /** The areas of the layer the report counted by, in its order, then those that counted nothing. */
  areas: AreaCount[];
  /** The records in no area the report can name, by why, as it names each ("Outside the areas", "No location"). */
  elsewhere: AreaCount[];
  /** Some records are not placed in an area yet, so an area the report left out cannot be said to have none. */
  unplaced: boolean;
  /** The same of last year's days, whose figures by area may then be low and are not written. */
  unplacedEarlier: boolean;
  total: number | null;
  /** The largest figure of an area, for the shade and the bars. */
  most: number;
}

/**
 * The by-area run as counts per area. The report leaves out an area that counted nothing in the period and in the one
 * it is compared with; `listed`, the layer's areas as they are in force, gives each of those its row of none, so every
 * beat on the drawing is accounted for. While records wait to be placed in an area, an area left out gets no row: they
 * may be its own. A row whose figure is withheld is not drawn as none.
 */
export function areaCountsOf(result: ReportResult, listed: readonly { code: string; name: string }[] = []): AreaCounts {
  const rows = result.rows ?? [];
  const counted: AreaCount[] = rows.flatMap((r) => {
    const cell = cellOf(r.cells);
    if (!cell || cell.value === null || cell.value === undefined) return [];
    return [{ code: r.key, label: r.label, value: cell.value, earlier: cell.samePeriodLastYear?.value ?? null }];
  });
  const inReport = new Set(rows.map((r) => r.key));
  const waiting = rows.find((r) => r.key === notPlacedRow);
  const unplaced = waiting !== undefined && cellOf(waiting.cells)?.value !== 0;
  const unplacedEarlier = (cellOf(waiting?.cells)?.samePeriodLastYear?.value ?? 0) > 0;
  const areas = [
    ...counted.filter((r) => !rowsOfNoArea.has(r.code)),
    ...(unplaced ? [] : listed)
      .map((a) => ({ code: areaRowKey(a.code), label: areaHeading(a.code, a.name), value: 0, earlier: 0 }))
      .filter((a) => !inReport.has(a.code)),
  ];
  return {
    areas,
    elsewhere: counted.filter((r) => rowsOfNoArea.has(r.code)),
    unplaced,
    unplacedEarlier,
    total: cellOf(result.total?.cells)?.value ?? null,
    most: Math.max(0, ...areas.map((a) => a.value)),
  };
}

/**
 * Whether last year's figures are written: some area has one (an agency's first year has none), and every record of last
 * year's days is placed.
 */
export const hasEarlierAreas = (counts: AreaCounts) =>
  !counts.unplacedEarlier && counts.areas.some((a) => (a.earlier ?? 0) > 0);

/** With more areas than are ever drawn (census tracts), this many have a bar and the rest are one. */
const mostBars = 24;

/** How many bars a layer of this many areas is drawn with, the records in no area aside. */
export const barsFor = (areas: number) => (areas > mostLabels ? mostBars + 1 : areas);

/** The areas as bars, the most first, then the records in no area, by why, so the bars add up to the total. */
export function areaBars(counts: AreaCounts): BarItem[] {
  const compared = hasEarlierAreas(counts);
  const mostFirst = [...counts.areas].sort(
    (a, b) => b.value - a.value || a.label.localeCompare(b.label, undefined, { numeric: true }),
  );
  const shown = mostFirst.length > mostLabels ? mostBars : mostFirst.length;
  const rest = mostFirst.slice(shown);
  const others = {
    code: 'other-areas',
    label: `All other areas (${count(rest.length)})`,
    value: rest.reduce((sum, a) => sum + a.value, 0),
    earlier: rest.reduce((sum, a) => sum + (a.earlier ?? 0), 0),
  };
  const elsewhere = counts.elsewhere.filter((a) => a.value > 0 || (compared && (a.earlier ?? 0) > 0));
  return [...mostFirst.slice(0, shown), ...(rest.length > 0 ? [others] : []), ...elsewhere].map((a) => ({
    key: a.code,
    label: a.label,
    value: a.value,
    text: count(a.value),
    ...(compared && a.earlier !== null ? { note: `${count(a.earlier)} last year` } : {}),
  }));
}

/**
 * A table's rows by their totals, the most first: the first `top` each on its own bar and the rest together under
 * `rest`, so the bars add up to the total (as the home page's offense mix does for offenses).
 */
export function topRows(result: ReportResult, top: number, rest: string): BarItem[] {
  const counted = (result.rows ?? [])
    .map((r) => ({ key: r.key, label: r.label, value: cellOf(r.cells)?.value ?? 0 }))
    .filter((r) => r.value > 0)
    .sort((a, b) => b.value - a.value || a.label.localeCompare(b.label));
  const others = counted.slice(top).reduce((sum, r) => sum + r.value, 0);
  return [
    ...counted.slice(0, top),
    ...(others > 0 ? [{ key: 'other', label: `${rest} (${counted.length - top})`, value: others }] : []),
  ].map((r) => ({ ...r, text: count(r.value) }));
}

/**
 * The open cases by age, from the workload table's total row: one bar per age band, in the report's order, the youngest
 * first, so the bars read left to right as time passing. Empty when no case is open.
 */
export function caseAges(result: ReportResult): BarItem[] {
  const bands = (result.columns ?? []).filter((c) => c.key !== totalColumn);
  const bars = bands.map((band) => {
    const value = cellOf(result.total?.cells, undefined, band.key)?.value ?? null;
    return { key: band.key, label: band.label, value, text: value === null ? 'n/a' : count(value) };
  });
  return bars.some((b) => (b.value ?? 0) > 0) ? bars : [];
}

/** The measures of the clearance report the chart reads (ReportMeasures). */
const occurred = 'offenses';
const clearedSince = 'clearances.cohort';
const clearedShare = 'clearances.cohort-rate';

export interface ClearanceBar extends BarItem {
  /** The offenses that occurred in the period, the share's denominator. */
  of: number;
}

/**
 * The share of the period's offenses cleared since, by FBI category: the cohort rate (D7), which cannot pass 100%, with
 * both of its counts under its name ("40.0%", "2 of 5 cleared"), since a share of five offenses is not a share of five hundred. A
 * category with no offense has no share and no bar; one whose share is withheld (D11) reads "n/a"; and with every
 * share withheld (the reader lacks arrest.read or citation.read) there are no bars at all.
 */
export function clearanceBars(result: ReportResult): ClearanceBar[] {
  const bars = (result.rows ?? []).flatMap((r): ClearanceBar[] => {
    const of = cellOf(r.cells, occurred)?.value ?? 0;
    if (of <= 0) return [];
    const cleared = cellOf(r.cells, clearedSince)?.value;
    const share = cellOf(r.cells, clearedShare)?.value;
    const known = share !== null && share !== undefined && cleared !== null && cleared !== undefined;
    return [
      {
        key: r.key,
        label: r.label,
        value: known ? share * 100 : null,
        text: known ? `${(share * 100).toFixed(1)}%` : 'n/a',
        ...(known ? { note: `${count(cleared)} of ${count(of)} cleared` } : {}),
        of,
      },
    ];
  });
  // With every share withheld (a reader who cannot read both arrests and citations) there is nothing to draw.
  return bars.some((b) => b.value !== null) ? bars : [];
}

/** "2026-12-27" as "Dec 27, 2026". */
export function formatDay(value: string): string {
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(value);
  return m ? `${months[Number(m[2]) - 1]} ${Number(m[3])}, ${m[1]}` : value;
}
