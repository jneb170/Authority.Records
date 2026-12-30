// What came to a connection together (a file, messages processed again, what waited while it was paused, what a stop left) and is
// accepted automatically together (roadmap 1G.0 PR 23, second part, automatic acceptance): how large one may be with nobody asked,
// the count of a larger one, and a person's confirmation of it. Reading takes interface.read, or for an upload the permission that
// uploads (its own page's read, fileImportQueries.ts); confirming takes the permission that sent it, which `mayConfirm` says.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { interfaceKeys } from './api';

export type AcceptanceBatch = components['schemas']['InterfaceAcceptanceBatchDto'];

/** How often one the engine is at work on is read, and how many times before the page asks instead. */
export const acceptancePollMs = 5_000;
export const acceptancePolls = 90;

/** The engine is at work on it, so its numbers move by themselves. While the connection is paused nothing does. */
export const isWorking = (batch: AcceptanceBatch) =>
  batch.connectionLive && (batch.state === 'Counting' || batch.state === 'Accepting');

/** Those that wait for a person or are being worked on, and the latest of the others. `from` is how many reads were made before this look. */
export const acceptanceBatchesQuery = (connectionId: string, from = 0) =>
  queryOptions({
    queryKey: interfaceKeys.batches(connectionId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/acceptance/batches', {
          params: { path: { id: connectionId } },
          signal,
        }),
      ),
    refetchInterval: ({ state }) =>
      state.status !== 'error' && state.data?.some(isWorking) && state.dataUpdateCount < from + acceptancePolls
        ? acceptancePollMs
        : false,
  });

export const acceptanceBatchQuery = (connectionId: string, batchId: string, from = 0) =>
  queryOptions({
    queryKey: [...interfaceKeys.batches(connectionId), batchId] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/acceptance/batches/{batchId}', {
          params: { path: { id: connectionId, batchId } },
          signal,
        }),
      ),
    refetchInterval: ({ state }) =>
      state.status !== 'error' && state.data && isWorking(state.data) && state.dataUpdateCount < from + acceptancePolls
        ? acceptancePollMs
        : false,
  });

/** Confirms the count that was read. Another count by now is refused (`concurrency`), to be read again. */
export async function confirmBatch(connectionId: string, batch: AcceptanceBatch): Promise<void> {
  const body = { reports: batch.reports ?? 0, corrections: batch.corrections ?? 0 };
  const batchId = batch.id;
  if (batch.origin === 'File')
    await unwrap(() =>
      api.POST('/api/v1/interfaces/batches/{batchId}/confirm', { params: { path: { batchId } }, body }),
    );
  else if (batch.origin === 'ProcessedAgain')
    await unwrap(() =>
      api.POST('/api/v1/interfaces/messages/batches/{batchId}/confirm', { params: { path: { batchId } }, body }),
    );
  else
    await unwrap(() =>
      api.POST('/api/v1/interfaces/connections/{id}/acceptance/batches/{batchId}/confirm', {
        params: { path: { id: connectionId, batchId } },
        body,
      }),
    );
}

const count = (n: number) => n.toLocaleString('en-US');

export const reportCount = (n: number) => `${count(n)} draft ${n === 1 ? 'report' : 'reports'}`;
export const correctionCount = (n: number) => `${count(n)} ${n === 1 ? 'correction' : 'corrections'}`;

/** "45 draft reports and 3 corrections": those there are any of, or "nothing". */
export const inBoth = (reports: number, corrections: number) =>
  [reports > 0 && reportCount(reports), corrections > 0 && correctionCount(corrections)]
    .filter(Boolean)
    .join(' and ') || 'nothing';

/** What came together, in words. A word a later version stored is still so many records. */
export function batchTitle({ origin, size }: Pick<AcceptanceBatch, 'origin' | 'size'>): string {
  const records = `${count(size)} ${size === 1 ? 'record' : 'records'}`;
  switch (origin) {
    case 'File':
      return `A file of ${records}`;
    case 'ProcessedAgain':
      return `${count(size)} ${size === 1 ? 'message' : 'messages'} processed again`;
    case 'PutLive':
      return `${records} that waited while the connection was paused`;
    case 'StartedAgain':
      return `${count(size)} left while acceptance was stopped`;
    default:
      return records;
  }
}

/** Who sent it, in words that go before a name. */
export const batchMadeBy: Record<string, string> = {
  File: 'Uploaded by',
  ProcessedAgain: 'Sent back by',
  PutLive: 'Turned on by',
  StartedAgain: 'Started again by',
};
