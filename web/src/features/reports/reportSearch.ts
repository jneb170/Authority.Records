// A standard report's filters as URL search parameters (spec "UI (React)": the period, comparison, areas, units, date
// basis and the report's choices live in the URL, so a view can be shared and reproduced). Every value is optional and
// a bad one falls back to its default; the server still checks each against the report (a choice it does not offer, a
// code that is not a NIBRS code) and the screen shows its refusal. Nothing here is typed text about a person: the areas
// are ZIP codes or city names, the codes NIBRS codes and the units ids, each a code the audit row keeps (D30).
import { z } from 'zod';
import type {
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
/** A short code or choice key (the server's keys are short; the audit row keeps them whole). */
const key = z.string().trim().min(1).max(100);
/** A list from the URL: a bad entry drops the whole list, so nothing half-read is sent. */
const list = (item: z.ZodType<string>) => z.array(item).max(50).optional().catch(undefined);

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
  areas: list(z.string().trim().min(1).max(100)),
  units: list(z.string().regex(uuid)),
  codes: list(z.string().trim().min(1).max(10)),
});

export type ReportSearch = z.infer<typeof reportSearch>;

/** The period a report runs over when the URL names none: the year to date (D18's "the selected year"). */
export const defaultPeriod: ReportRelativePeriod = 'YearToDate';

/** The parameters a view sends: the URL's, with the period defaulted. Both dates, or else a relative period. */
export function toParameters(s: ReportSearch): ReportParameters {
  const custom = s.from !== undefined && s.to !== undefined;
  return {
    from: custom ? s.from : null,
    to: custom ? s.to : null,
    relative: custom ? null : (s.period ?? defaultPeriod),
    comparison: s.compare ?? 'None',
    rows: s.rows ?? null,
    columns: s.columns ?? null,
    measure: s.measure ?? null,
    split: s.split ?? null,
    dateBasis: s.basis ?? null,
    grouping: s.grouping ?? null,
    areas: s.areas ?? [],
    owningUnitIds: s.units ?? [],
    codes: s.codes ?? [],
  };
}

/** A drill-down's search: the run's own parameters, and the cell. */
export const cellSearch = reportSearch.extend({
  cellMeasure: key.optional().catch(undefined),
  cellRow: z.string().max(200).optional().catch(undefined),
  cellColumn: z.string().max(200).optional().catch(undefined),
  cellPeriod: z.enum(cellPeriods).optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z.number().int().min(1).max(200).optional().catch(undefined),
});

export type CellSearch = z.infer<typeof cellSearch>;

/** The cell a drill-down's URL names, or undefined when it names no measure. A row or column left out is the total's. */
export function toCell(s: CellSearch): ReportCellReference | undefined {
  if (!s.cellMeasure) return undefined;
  return {
    measure: s.cellMeasure,
    row: s.cellRow ?? null,
    column: s.cellColumn ?? null,
    period: s.cellPeriod ?? 'Current',
  };
}

/** A drill-down's URL for a cell of a run made with `search`. */
export function cellLink(search: ReportSearch, cell: { measure: string; row: string | null; column: string | null }) {
  return {
    ...search,
    cellMeasure: cell.measure,
    cellRow: cell.row ?? undefined,
    cellColumn: cell.column ?? undefined,
  } satisfies CellSearch;
}

/** The report's own search, without the cell and paging of a drill-down. */
export function withoutCell(s: CellSearch): ReportSearch {
  // eslint-disable-next-line @typescript-eslint/no-unused-vars -- picked out to leave the report's own parameters
  const { cellMeasure, cellRow, cellColumn, cellPeriod, page, size, ...report } = s;
  return report;
}
