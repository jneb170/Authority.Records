// The media blotter and public statistics over /api/v1 (roadmap 1.21, Documents/specs/1.21-reports.md, D37 to D43;
// Modules.Records.UI/Api/PublicOutputApiEndpoints.cs): the fixed catalogue of public tables, what is prepared and waiting
// for issue, a prepared output as it will print, prepare, issue, and the issued outputs with their stored files. The
// server decides everything: what a row or a figure prints, what is suppressed and how ("fewer than 5", "withheld"),
// what is held, who may prepare and who may issue (reports.public, the preparer roles, the separation setting). The
// screens show what it returns and never recompute a figure.
//
// Preparing, reading a prepared output, issuing and downloading each write an audit row (a List, a Report, a View, an
// Export), so none is sent again on its own: no refetch on window focus, none on mount while the answer is in the cache.
// The lists of what was prepared and issued are reference reads, read when the screen opens and after the user's own
// prepare or issue.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';

export type PublicTableDefinition = components['schemas']['PublicTableDefinition'];
export type PreparedSummary = components['schemas']['PreparedPublicOutputSummary'];
export type PreparedOutput = components['schemas']['PreparedPublicOutputDto'];
export type PreparedBlotter = components['schemas']['PreparedBlotterDto'];
export type PreparedStatistics = components['schemas']['PreparedStatisticsDto'];
export type BlotterRow = components['schemas']['BlotterRowContent'];
export type PublicTable = components['schemas']['PublicTableDto'];
export type PublicTableRow = components['schemas']['PublicTableRowDto'];
export type IssuedOutput = components['schemas']['IssuedPublicOutputDto'];
export type IssuedSummary = components['schemas']['IssuedPublicOutputSummary'];

/** PublicOutputs.MediaBlotter and PublicOutputs.PublicStatistics. */
export const mediaBlotter = 'MediaBlotter';
export const publicStatistics = 'PublicStatistics';

/** A prepared output's status (PublicOutputs.Prepared, Issued). */
export const issuedStatus = 'Issued';

/** Read once per request the user makes: not again on focus, mount or reconnect. */
const readOnce = {
  staleTime: Infinity,
  refetchOnWindowFocus: false,
  refetchOnMount: false,
  retry: false,
} as const;

export const publicKeys = {
  all: ['public-outputs'] as const,
  tables: ['public-outputs', 'tables'] as const,
  prepared: ['public-outputs', 'prepared'] as const,
  issued: ['public-outputs', 'issued'] as const,
  output: (id: string) => ['public-outputs', 'output', id] as const,
};

/** The fixed catalogue of public tables the reader's agency offers (a table reading a switched-off module is absent). */
export const publicTablesQuery = queryOptions({
  queryKey: publicKeys.tables,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/public-outputs/tables', { signal })),
  staleTime: 5 * 60_000,
  refetchOnWindowFocus: false,
});

/** What is prepared and waiting for issue, newest first, each with whether the reader may issue it. */
export const preparedListQuery = queryOptions({
  queryKey: publicKeys.prepared,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/public-outputs/prepared', { signal })),
  refetchOnWindowFocus: false,
});

/** The outputs issued, newest first, with their output numbers, SHA-256 and the issue each replaces. */
export const issuedListQuery = queryOptions({
  queryKey: publicKeys.issued,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/reports/issued', { signal })),
  refetchOnWindowFocus: false,
});

/**
 * A prepared output as it will print (GET, audited as a view naming the blotter's records). Just after a prepare its
 * answer is already in the cache (`seedPrepared`), with the count left out that only a prepare returns.
 */
export const preparedQuery = (id: string) =>
  queryOptions({
    queryKey: publicKeys.output(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/reports/public-outputs/prepared/{id}', { signal, params: { path: { id } } })),
    ...readOnce,
  });

/** Prepares the media blotter for one agency-local date, with the preparer's decisions about held rows. */
export const prepareBlotter = (body: { date: string; confirmedAges?: string[]; leftOutRows?: string[] }) =>
  unwrap(() => api.POST('/api/v1/reports/public-outputs/prepared/blotter', { body }));

/** Prepares a public table for one whole calendar period that has ended. */
export const prepareStatistics = (body: { table: string; period: string; start: string }) =>
  unwrap(() => api.POST('/api/v1/reports/public-outputs/prepared/statistics', { body }));

/** Issues a prepared output: it leaves the agency and cannot be recalled. */
export const issueOutput = (id: string, expectedVersion: string) =>
  unwrap(() =>
    api.POST('/api/v1/reports/public-outputs/prepared/{id}/issue', {
      params: { path: { id } },
      body: { expectedVersion },
    }),
  );

/** The stored PDF of an issued output, byte for byte as issued (each download is its own Export row). */
export const issuedFile = (id: string) => () =>
  api.GET('/api/v1/reports/issued/{id}/file', { params: { path: { id } }, parseAs: 'blob' });

/** Puts a prepare's answer in the cache as the prepared output, so opening it reads nothing again. */
export function seedPrepared(client: QueryClient, prepared: PreparedOutput, id: string) {
  client.setQueryData(publicKeys.output(id), prepared);
  void client.invalidateQueries({ queryKey: publicKeys.prepared });
}

/** After an issue: the prepared output is issued, and both lists change. */
export function markIssued(client: QueryClient, id: string) {
  client.setQueryData<PreparedOutput>(publicKeys.output(id), (old) =>
    old
      ? {
          ...old,
          blotter: old.blotter && { ...old.blotter, status: issuedStatus, mayIssue: false },
          statistics: old.statistics && { ...old.statistics, status: issuedStatus, mayIssue: false },
        }
      : old,
  );
  void client.invalidateQueries({ queryKey: publicKeys.prepared });
  void client.invalidateQueries({ queryKey: publicKeys.issued });
}
