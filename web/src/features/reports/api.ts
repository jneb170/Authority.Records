// Reports over /api/v1 (roadmap 1.21, Documents/specs/1.21-reports.md, "API Changes"; Modules.Records.UI/Api/
// ReportApiEndpoints.cs and, for the files, OutputApiEndpoints.cs): the catalog, a standard report's run, a cell's
// drill-down, the daily activity report, and their print and export. The server decides everything: counts follow the
// reader's visibility (D10), a record type the reader cannot read is withheld and named, never shown as zero (D11), and
// every run is audited (D30, D31).
//
// A run, a drill-down and the daily report each write an audit row, so none is sent again on its own: no refetch on
// window focus, none on mount while the answer is in the cache, and never on a timer. The user runs a report again
// with "Run again" (a refetch), or by changing its filters and pressing Run.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { reportCatalogKey } from '../../api/areaLayers';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type ReportCatalog = components['schemas']['ReportCatalogDto'];
export type StandardReport = components['schemas']['StandardReportDto'];
export type ReportMeasure = components['schemas']['ReportMeasureDto'];
export type ReportParameters = components['schemas']['ReportParameters'];
export type ReportResult = components['schemas']['ReportResult'];
export type ReportRow = components['schemas']['ReportRow'];
export type ReportCell = components['schemas']['ReportCell'];
export type ReportMetadata = components['schemas']['ReportMetadata'];
export type ReportComparisonValue = components['schemas']['ReportComparisonValue'];
export type ReportCellReference = components['schemas']['ReportCellReference'];
export type ReportCellRows = components['schemas']['ReportCellRows'];
export type ReportCellRow = components['schemas']['ReportCellRow'];
export type ReportWithheld = components['schemas']['ReportWithheld'];
export type ReportCountingNote = components['schemas']['ReportCountingNote'];
export type DailyActivity = components['schemas']['DailyActivityDto'];
export type ReportDateBasis = components['schemas']['ReportDateBasis'];
export type ReportPeriodGrouping = components['schemas']['ReportPeriodGrouping'];
export type ReportRelativePeriod = components['schemas']['ReportRelativePeriod'];
export type ReportComparison = components['schemas']['ReportComparison'];
export type ReportCellPeriod = components['schemas']['ReportCellPeriod'];
export type ReportCellPart = components['schemas']['ReportCellPart'];
export type MeasureKind = components['schemas']['MeasureKind'];

/** What a run of the daily activity report asks for: a date, or a window of up to 24 hours (agency wall-clock times). */
export type DailyWindow = { date?: string } | { from: string; to: string };

/** A run sent once per request the user makes (see the header): not again on focus, mount or reconnect. */
const runOnce = {
  staleTime: Infinity,
  refetchOnWindowFocus: false,
  refetchOnMount: false,
  retry: false,
} as const;

export const reportKeys = {
  all: ['reports'] as const,
  catalog: reportCatalogKey,
  run: (key: string, parameters: ReportParameters) => ['reports', 'run', key, parameters] as const,
  cellRows: (key: string, parameters: ReportParameters, cell: ReportCellReference, page: number, size: number) =>
    ['reports', 'cell-rows', key, parameters, cell, page, size] as const,
  daily: (window: DailyWindow) => ['reports', 'daily-activity', window] as const,
};

/** The standard reports the reader may run, with their choices, and every measure's "How this is counted". */
export const reportCatalogQuery = queryOptions({
  queryKey: reportKeys.catalog,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/catalog', { signal })),
  staleTime: 5 * 60_000,
});

/** A standard report's run (POST, audited as a Report naming no record). */
export const reportRunQuery = (key: string, parameters: ReportParameters) =>
  queryOptions({
    queryKey: reportKeys.run(key, parameters),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/reports/standard/{key}/run', {
          signal,
          params: { path: { key } },
          body: parameters,
        }),
      ),
    ...runOnce,
  });

/** A page of the rows a cell counted (POST, audited as a List naming the records on the page). */
export const reportCellRowsQuery = (
  key: string,
  parameters: ReportParameters,
  cell: ReportCellReference,
  page: number,
  size: number,
) =>
  queryOptions({
    queryKey: reportKeys.cellRows(key, parameters, cell, page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/reports/cell-rows', {
          signal,
          body: { report: { standardKey: key }, parameters, cell, page, pageSize: size },
        }),
      ),
    ...runOnce,
    // The page shown stays while the next page of the same cell loads.
    placeholderData: (previous, previousQuery) =>
      previousQuery && JSON.stringify(previousQuery.queryKey.slice(2, 5)) === JSON.stringify([key, parameters, cell])
        ? keepPreviousData(previous)
        : undefined,
  });

/** The daily activity report (GET, audited as a List naming every record shown). */
export const dailyActivityQuery = (window: DailyWindow) =>
  queryOptions({
    queryKey: reportKeys.daily(window),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/reports/daily-activity', {
          signal,
          params: {
            query: 'from' in window ? { From: window.from, To: window.to } : window.date ? { Date: window.date } : {},
          },
        }),
      ),
    ...runOnce,
  });

/** A standard report's result as a PDF or CSV (POST /reports/export, logged and audited as an export). */
export const exportReport = (key: string, format: 'Pdf' | 'Csv', parameters: ReportParameters) => () =>
  api.POST('/api/v1/reports/export', {
    body: { report: { standardKey: key }, format, parameters },
    parseAs: 'blob',
  });

/** The daily activity report as a PDF or CSV, for the same date or window as the screen. */
export const exportDailyActivity = (format: 'Pdf' | 'Csv', window: DailyWindow) => () =>
  api.POST('/api/v1/reports/export', {
    body: { report: { standardKey: dailyActivityKey }, format, ...window },
    parseAs: 'blob',
  });

/** The catalog's key, and route, of the daily activity report. */
export const dailyActivityKey = 'daily-activity';
