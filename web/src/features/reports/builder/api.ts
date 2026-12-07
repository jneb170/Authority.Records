// The custom report builder over /api/v1 (roadmap 1.28; Documents/specs/1.21-reports.md, D22 to D26, "API Changes";
// Modules.Records.UI/Api/ReportApiEndpoints.cs and, for the files, OutputApiEndpoints.cs): the saved reports and code
// groups, a definition's run, a saved report's run, a list of records, a figure's drill-down, and their files. The
// server decides everything: the field catalog is the reader's (GET /reports/catalog's sources), a field whose permission
// the reader lacks is refused naming it, a column is left out and named, and every run is audited (D30, D31).
//
// A run, a page of a list and a drill-down each write an audit row, so none is sent again on its own: nothing runs as
// the definition changes, nothing refetches on focus, on mount or on a timer. The user runs a report with Run.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import { Permissions } from '../../../auth/permissions';
import type { components } from '../../../api/schema.gen';
import type { ReportCellReference, ReportParameters } from '../api';

export type ReportDefinition = components['schemas']['ReportDefinition'];
export type ReportFilter = components['schemas']['ReportFilter'];
export type ReportOutput = components['schemas']['ReportOutput'];
export type ReportSharing = components['schemas']['ReportSharing'];
export type ReportSource = components['schemas']['ReportSourceDto'];
export type ReportField = components['schemas']['ReportFieldDto'];
export type ReportFieldValue = components['schemas']['ReportFieldValue'];
export type ReportReference = components['schemas']['ReportReference'];
export type ReportRecordsPage = components['schemas']['ReportRecordsPage'];
export type ReportRecordRow = components['schemas']['ReportRecordRow'];
export type SavedReport = components['schemas']['SavedReportDto'];
export type SavedReportSummary = components['schemas']['SavedReportSummaryDto'];
export type SavedReports = components['schemas']['SavedReportsDto'];
export type SaveReportRequest = components['schemas']['SaveReportRequest'];
export type ShareRequest = components['schemas']['ShareRequest'];
export type CodeGroup = components['schemas']['ReportCodeGroupDto'];
export type CodeGroups = components['schemas']['ReportCodeGroupsDto'];
export type CodeGroupKind = components['schemas']['ReportCodeGroupKind'];
export type SaveCodeGroupRequest = components['schemas']['SaveCodeGroupRequest'];
export type ReportPerson = components['schemas']['ReportFilterPersonDto'];

/** What a run names: a saved report as it is saved, or a definition sent with the request (the builder's own). */
export type BuilderReference = { savedReportId: string } | { definition: ReportDefinition };

/** A run sent once per request the user makes (see the header): not again on focus, mount or reconnect. */
const runOnce = {
  staleTime: Infinity,
  refetchOnWindowFocus: false,
  refetchOnMount: false,
  retry: false,
} as const;

export const builderKeys = {
  saved: ['reports', 'saved'] as const,
  savedReport: (id: string) => ['reports', 'saved', id] as const,
  codeGroups: ['reports', 'code-groups'] as const,
  officers: ['reports', 'officers'] as const,
  investigators: ['reports', 'investigators'] as const,
  officerNames: (keys: readonly string[]) => ['reports', 'officers', 'named', keys] as const,
  investigatorNames: (keys: readonly string[]) => ['reports', 'investigators', 'named', keys] as const,
  chargeLabels: (ids: readonly string[]) => ['charges', 'labels', ids] as const,
  run: (reference: BuilderReference, parameters: ReportParameters) =>
    ['reports', 'builder-run', reference, parameters] as const,
  rows: (reference: BuilderReference, parameters: ReportParameters, page: number, size: number) =>
    ['reports', 'builder-rows', reference, parameters, page, size] as const,
  cellRows: (
    reference: BuilderReference,
    parameters: ReportParameters,
    cell: ReportCellReference,
    page: number,
    size: number,
  ) => ['reports', 'builder-cell-rows', reference, parameters, cell, page, size] as const,
};

/** The saved reports the reader may run: theirs, those shared with them, and for admin.config the agency's others. */
export const savedReportsQuery = queryOptions({
  queryKey: builderKeys.saved,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/saved', { signal })),
});

/** A saved report's definition (a Reference read: a definition holds no record, D31). */
export const savedReportQuery = (id: string) =>
  queryOptions({
    queryKey: builderKeys.savedReport(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/saved/{id}', { signal, params: { path: { id } } })),
    // Read for each visit (the screen waits for it), never shown from an older copy: a run by its id runs the report as
    // it now is. The definition being edited is the screen's; a read on focus would only replace its base version.
    refetchOnMount: 'always',
    refetchOnWindowFocus: false,
  });

/** The agency code groups the reader may use (D26). */
export const codeGroupsQuery = queryOptions({
  queryKey: builderKeys.codeGroups,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/code-groups', { signal })),
});

/** Read once per visit, when its filter is shown, never on focus: each read is audited as a List naming every value. */
const readOnce = { staleTime: Infinity, refetchOnWindowFocus: false, retry: false } as const;

/**
 * The officers the officer filter may choose (GET /reports/officers; spec Review "PR 8", item 4): those on the issued
 * citations the reader may open, for a holder of reports.officer, reports.build and citation.read.
 */
export const reportOfficersQuery = queryOptions({
  queryKey: builderKeys.officers,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/officers', { signal })),
  ...readOnce,
});

/**
 * The investigators the investigator filter may choose (GET /reports/investigators): those of the cases the reader may
 * open, for a holder of reports.officer, reports.build, incident.read and case.read.
 */
export const reportInvestigatorsQuery = queryOptions({
  queryKey: builderKeys.investigators,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/investigators', { signal })),
  ...readOnce,
});

/**
 * What the server asks, besides reports.officer, before it names a people filter's values: the reads of the source each
 * list is read from (the citations source for officers, the cases source for investigators). A reader without them is
 * refused, so the screen does not ask.
 */
export const peopleListNeeds = {
  officer: [Permissions.citationRead],
  investigator: [Permissions.incidentRead, Permissions.caseRead],
} as const;

/**
 * The officers a saved report's officer filter holds, and only those (GET /reports/officers?keys=, the owner's ruling of
 * 6 December 2026 on #496): for a reader who runs the report without building, so holds no reports.build, with
 * reports.officer and citation.read. Labelled as the whole list labels them; a value on no record the reader may open is
 * not named. Audited as a List naming each officer named, so it is read once per visit.
 */
export const reportOfficerNamesQuery = (keys: readonly string[]) =>
  queryOptions({
    queryKey: builderKeys.officerNames(keys),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/reports/officers', { signal, params: { query: { keys: [...keys] } } })),
    ...readOnce,
  });

/** The investigators a saved report's investigator filter holds, and only those, as reportOfficerNamesQuery. */
export const reportInvestigatorNamesQuery = (keys: readonly string[]) =>
  queryOptions({
    queryKey: builderKeys.investigatorNames(keys),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/reports/investigators', { signal, params: { query: { keys: [...keys] } } })),
    ...readOnce,
  });

/**
 * The names of the charges a saved report's charge filter holds, as a report names them (GET /charges/labels,
 * charge.read): the picker names only the charges chosen on this screen. Reference data, read once.
 */
export const chargeLabelsQuery = (ids: readonly string[]) =>
  queryOptions({
    queryKey: builderKeys.chargeLabels(ids),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/charges/labels', { signal, params: { query: { ids: [...ids] } } })),
    staleTime: Infinity,
    refetchOnWindowFocus: false,
  });

/**
 * A run of a table or chart: a saved report as saved (POST /reports/saved/{id}/run, reports.run), or a definition
 * (POST /reports/run, which also needs reports.build: running a definition one is composing is building). Audited as a
 * Report naming no record.
 */
export const builderRunQuery = (reference: BuilderReference, parameters: ReportParameters) =>
  queryOptions({
    queryKey: builderKeys.run(reference, parameters),
    queryFn: ({ signal }) =>
      'savedReportId' in reference
        ? unwrap(() =>
            api.POST('/api/v1/reports/saved/{id}/run', {
              signal,
              params: { path: { id: reference.savedReportId } },
              body: parameters,
            }),
          )
        : unwrap(() =>
            api.POST('/api/v1/reports/run', { signal, body: { definition: reference.definition, parameters } }),
          ),
    ...runOnce,
  });

/** A page of a list of records (row-level output; POST /reports/rows, audited as a List naming the records shown). */
export const builderRowsQuery = (
  reference: BuilderReference,
  parameters: ReportParameters,
  page: number,
  size: number,
) =>
  queryOptions({
    queryKey: builderKeys.rows(reference, parameters, page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/reports/rows', {
          signal,
          body: { report: reference, parameters, page, pageSize: size },
        }),
      ),
    ...runOnce,
    // The page shown stays while the next page of the same run loads.
    placeholderData: (previous, previousQuery) =>
      previousQuery && JSON.stringify(previousQuery.queryKey.slice(2, 4)) === JSON.stringify([reference, parameters])
        ? keepPreviousData(previous)
        : undefined,
  });

/** A page of the rows a figure counted (POST /reports/cell-rows, audited as a List naming the records shown). */
export const builderCellRowsQuery = (
  reference: BuilderReference,
  parameters: ReportParameters,
  cell: ReportCellReference,
  page: number,
  size: number,
) =>
  queryOptions({
    queryKey: builderKeys.cellRows(reference, parameters, cell, page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/reports/cell-rows', {
          signal,
          body: { report: reference, parameters, cell, page, pageSize: size },
        }),
      ),
    ...runOnce,
    placeholderData: (previous, previousQuery) =>
      previousQuery &&
      JSON.stringify(previousQuery.queryKey.slice(2, 5)) === JSON.stringify([reference, parameters, cell])
        ? keepPreviousData(previous)
        : undefined,
  });

/** A custom report's file (POST /reports/export): its figures, or its list of records, as a PDF or CSV. */
export const exportBuilderReport =
  (reference: BuilderReference, format: 'Pdf' | 'Csv', parameters: ReportParameters) => () =>
    api.POST('/api/v1/reports/export', { body: { report: reference, format, parameters }, parseAs: 'blob' });

export const createSavedReport = (body: SaveReportRequest) => unwrap(() => api.POST('/api/v1/reports/saved', { body }));

export const updateSavedReport = (id: string, body: SaveReportRequest) =>
  unwrap(() => api.PUT('/api/v1/reports/saved/{id}', { params: { path: { id } }, body }));

export const shareSavedReport = (id: string, body: ShareRequest) =>
  unwrap(() => api.PUT('/api/v1/reports/saved/{id}/sharing', { params: { path: { id } }, body }));

export const deleteSavedReport = (id: string, expectedVersion: string) =>
  unwrap(() => api.DELETE('/api/v1/reports/saved/{id}', { params: { path: { id } }, body: { expectedVersion } }));

export const createCodeGroup = (body: SaveCodeGroupRequest) =>
  unwrap(() => api.POST('/api/v1/reports/code-groups', { body }));

export const updateCodeGroup = (id: string, body: SaveCodeGroupRequest) =>
  unwrap(() => api.PUT('/api/v1/reports/code-groups/{id}', { params: { path: { id } }, body }));

export const shareCodeGroup = (id: string, body: ShareRequest) =>
  unwrap(() => api.PUT('/api/v1/reports/code-groups/{id}/sharing', { params: { path: { id } }, body }));

export const deleteCodeGroup = (id: string, expectedVersion: string) =>
  unwrap(() => api.DELETE('/api/v1/reports/code-groups/{id}', { params: { path: { id } }, body: { expectedVersion } }));
