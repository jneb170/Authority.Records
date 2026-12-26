// A standard report's filters as URL search parameters (spec "UI (React)": the period, comparison, areas, units, date
// basis and the report's choices live in the URL, so a view can be shared and reproduced). Every value is optional and
// a bad one falls back to its default; the server still checks each against the report (a choice it does not offer, a
// code that is not a NIBRS code) and the screen shows its refusal. Nothing here is typed text about a person: the areas
// are ZIP codes, city names or an area layer's codes, the codes NIBRS codes and the units ids, each a code the audit row keeps (D30).
import { z } from 'zod';
import type {
  ReportCellPart,
  ReportCellPeriod,
  ReportCellReference,
  ReportComparison,
  ReportDateBasis,
  ReportParameters,
  ReportPeriodGrouping,
  ReportRelativePeriod,
} from './api';

export const relativePeriods = [
  'Last7Days',
  'Last28Days',
  'MonthToDate',
  'YearToDate',
] as const satisfies readonly ReportRelativePeriod[];
export const comparisons = [
  'None',
  'PriorPeriod',
  'SamePeriodLastYear',
  'Both',
] as const satisfies readonly ReportComparison[];
export const dateBases = ['Occurred', 'Entered', 'Approved'] as const satisfies readonly ReportDateBasis[];
export const groupings = [
  'Day',
  'Week',
  'Month',
  'TwentyEightDays',
  'Quarter',
  'Year',
  'FiscalYear',
] as const satisfies readonly ReportPeriodGrouping[];
export const cellPeriods = [
  'Current',
  'PriorPeriod',
  'SamePeriodLastYear',
] as const satisfies readonly ReportCellPeriod[];
export const cellParts = ['Numerator', 'Denominator'] as const satisfies readonly ReportCellPart[];

export const relativeLabels: Record<ReportRelativePeriod, string> = {
  Last7Days: 'Last 7 days',
  Last28Days: 'Last 28 days',
  MonthToDate: 'Month to date',
  YearToDate: 'Year to date',
};

export const comparisonLabels: Record<ReportComparison, string> = {
  None: 'No comparison',
  PriorPeriod: 'The prior period',
  SamePeriodLastYear: 'The same period last year',
  Both: 'The prior period and last year',
};

export const dateBasisLabels: Record<ReportDateBasis, string> = {
  Occurred: 'When it occurred',
  Entered: 'When it was entered',
  Approved: 'When it was first approved',
};

export const groupingLabels: Record<ReportPeriodGrouping, string> = {
  Day: 'Day',
  Week: 'Week',
  Month: 'Month',
  TwentyEightDays: '28-day period',
  Quarter: 'Quarter',
  Year: 'Year',
  FiscalYear: 'Fiscal year',
};

const isoDate = /^\d{4}-\d{2}-\d{2}$/;
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
/** A choice key, as long as the server takes one (ReportLimits.MaxChoiceLength). */
const key = z.string().trim().min(1).max(40);
/**
 * A list from the URL, as long and with entries as long as the server takes them (ReportLimits: MaxAreas and
 * MaxAreaLength, MaxOwningUnits, MaxCodes and MaxCodeLength): a bad entry drops the whole list.
 */
const list = (item: z.ZodType<string>, max: number) => z.array(item).max(max).optional().catch(undefined);

/** ReportLimits.MaxAreas. */
export const maxAreas = 30;
/** ReportLimits.MaxAreaLength. */
const maxAreaLength = 40;
/** ReportLimits.MaxCodes and MaxCodeLength. */
const maxCodes = 50;
const maxCodeLength = 20;

/** What is wrong with a list the URL could not carry: dropped there, the report would count everything without a word. */
const listProblem = (entries: readonly string[], most: number, longest: number, what: string) => {
  if (entries.length > most) return `Give at most ${most} ${what}. There are ${entries.length}.`;
  const long = entries.find((e) => e.length > longest);
  return long && `"${long.slice(0, longest)}…" is too long. Put a comma between ${what}.`;
};
export const areasProblem = (areas: readonly string[]) => listProblem(areas, maxAreas, maxAreaLength, 'areas');
export const codesProblem = (codes: readonly string[]) => listProblem(codes, maxCodes, maxCodeLength, 'codes');

/** "75074, Plano" from a list, and the list back from what was typed: trimmed, empty entries dropped. */
export const joinList = (xs: readonly string[] | undefined) => (xs ?? []).join(', ');
export const splitList = (text: string) =>
  text
    .split(',')
    .map((x) => x.trim())
    .filter(Boolean);
/** A list as the form holds it: what was typed, or the entries ticked, one of which may have a comma of its own. */
export type Entries = string | readonly string[];
export const entriesOf = (x: Entries): readonly string[] => (typeof x === 'string' ? splitList(x) : x);
export const textOf = (x: Entries): string => (typeof x === 'string' ? x : joinList(x));

export const reportSearch = z.object({
  period: z.enum(relativePeriods).optional().catch(undefined),
  from: z.string().regex(isoDate).optional().catch(undefined),
  to: z.string().regex(isoDate).optional().catch(undefined),
  compare: z.enum(comparisons).optional().catch(undefined),
  rows: key.optional().catch(undefined),
  columns: key.optional().catch(undefined),
  measure: key.optional().catch(undefined),
  split: key.optional().catch(undefined),
  basis: z.enum(dateBases).optional().catch(undefined),
  grouping: z.enum(groupings).optional().catch(undefined),
  /** The layer whose codes `areas` are; without one they are ZIP codes and cities (roadmap 1.12, D24). */
  layer: z.string().regex(uuid).optional().catch(undefined),
  areas: list(z.string().trim().min(1).max(maxAreaLength), maxAreas),
  units: list(z.string().regex(uuid), 20),
  codes: list(z.string().trim().min(1).max(maxCodeLength), maxCodes),
});

export type ReportSearch = z.infer<typeof reportSearch>;

/** The period a report runs over when the URL names none: the year to date (D18's "the selected year"). */
export const defaultPeriod: ReportRelativePeriod = 'YearToDate';

/**
 * The comparison a report makes when the URL names none: offenses by period and area compare with the same months last
 * year (D18, the CompStat shape); the others with nothing. The catalog carries no default comparison, so it is named here.
 */
export const defaultComparison = (reportKey: string): ReportComparison =>
  reportKey === 'offenses-by-period-and-area' ? 'SamePeriodLastYear' : 'None';

/** The parameters a view sends: the URL's, with the period and comparison defaulted. Both dates, or else a relative period. */
export function toParameters(s: ReportSearch, reportKey: string): ReportParameters {
  const custom = s.from !== undefined && s.to !== undefined;
  return {
    from: custom ? s.from : null,
    to: custom ? s.to : null,
    relative: custom ? null : (s.period ?? defaultPeriod),
    comparison: s.compare ?? defaultComparison(reportKey),
    rows: s.rows ?? null,
    columns: s.columns ?? null,
    measure: s.measure ?? null,
    split: s.split ?? null,
    dateBasis: s.basis ?? null,
    grouping: s.grouping ?? null,
    // Sent without areas too (an address cut short, or with more than it can carry): the server then refuses the run, which would otherwise
    // count the whole agency.
    areaLayerId: s.layer ?? null,
    areas: s.areas ?? [],
    owningUnitIds: s.units ?? [],
    codes: s.codes ?? [],
  };
}

/**
 * A drill-down's search: the run's own parameters, the dates the run resolved them to, and the cell. The run's dates
 * (`runFrom`, `runTo`) hold a relative period still, so the rows listed after midnight are still those of the figure
 * clicked (D19); the report's own search, for the way back, keeps the period as the user chose it.
 */
export const cellSearch = reportSearch.extend({
  runFrom: z.string().regex(isoDate).optional().catch(undefined),
  runTo: z.string().regex(isoDate).optional().catch(undefined),
  cellMeasure: key.optional().catch(undefined),
  cellRow: z.string().max(100).optional().catch(undefined),
  cellColumn: z.string().max(100).optional().catch(undefined),
  cellPeriod: z.enum(cellPeriods).optional().catch(undefined),
  cellPart: z.enum(cellParts).optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z.number().int().min(1).max(200).optional().catch(undefined),
});

export type CellSearch = z.infer<typeof cellSearch>;

/** A figure of a run: its measure, row (null for the total row), column, and which period and part of a rate. */
export interface CellTarget {
  measure: string;
  row: string | null;
  column: string | null;
  period?: ReportCellPeriod;
  part?: ReportCellPart;
}

/** The cell a drill-down's URL names, or undefined when it names no measure. A row or column left out is the total's. */
export function toCell(s: CellSearch): ReportCellReference | undefined {
  if (!s.cellMeasure) return undefined;
  return {
    measure: s.cellMeasure,
    row: s.cellRow ?? null,
    column: s.cellColumn ?? null,
    period: s.cellPeriod ?? 'Current',
    part: s.cellPart ?? null,
  };
}

/** The parameters a drill-down sends: the run's, over the dates the run resolved. */
export function toCellParameters(s: CellSearch, reportKey: string): ReportParameters {
  const p = toParameters(withoutCell(s), reportKey);
  return s.runFrom && s.runTo ? { ...p, from: s.runFrom, to: s.runTo, relative: null } : p;
}

/** A drill-down's URL for a figure of a run made with `search`, which covered `from` to `to`. */
export function cellLink(search: ReportSearch, target: CellTarget, run: { from: string; to: string }): CellSearch {
  return {
    ...search,
    runFrom: run.from,
    runTo: run.to,
    cellMeasure: target.measure,
    cellRow: target.row ?? undefined,
    cellColumn: target.column ?? undefined,
    cellPeriod: target.period && target.period !== 'Current' ? target.period : undefined,
    cellPart: target.part ?? undefined,
  };
}

/** The report's own search, without the run's dates, the cell and the paging of a drill-down. */
export function withoutCell(s: CellSearch): ReportSearch {
  // eslint-disable-next-line @typescript-eslint/no-unused-vars -- picked out to leave the report's own parameters
  const { runFrom, runTo, cellMeasure, cellRow, cellColumn, cellPeriod, cellPart, page, size, ...report } = s;
  return report;
}
