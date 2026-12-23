// A day's file of calls, uploaded by a person (roadmap 1G.0 PRs 5a and 8): the requests, and what became of its items in
// words. A live connection's file is imported under interface.review; a connection in test takes a file under
// interface.configure, whose items add nothing. Both are followed the same way, by counts only.
import { useEffect, useRef } from 'react';
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { formatSize } from '../../components/attachmentForm';
import { sampleContentType } from './matching';

export type FileConnection = components['schemas']['InterfaceFileConnectionDto'];
export type FileBatch = components['schemas']['InterfaceBatchDto'];
export type BatchCount = components['schemas']['InterfaceBatchCountDto'];
export type Outcome = BatchCount['outcome'];
export type HeldCause = NonNullable<BatchCount['heldCause']>;

/** `test`: to a connection in test, for a holder of interface.configure. */
export type FileKind = 'live' | 'test';

export const fileImportKeys = {
  connections: ['interfaces', 'file-connections'] as const,
  batch: (kind: FileKind, id: string) => ['interfaces', 'batch', kind, id] as const,
};

/** The live connections that take a file: their names and limits, and nothing else of them. */
export const fileConnectionsQuery = queryOptions({
  queryKey: fileImportKeys.connections,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/interfaces/file-connections', { signal })),
});

/** How often an upload still being worked through is read, and how many times before the page asks instead. */
export const batchPollMs = 2_000;
export const batchPolls = 90;

/**
 * One upload. It is read again while its items are being worked through, and only then: the work ends on its own, and
 * after `batchPolls` reads, or one that failed, the page offers "Check again" instead (a paused connection's items wait for as long as it is).
 */
export const fileBatchQuery = (kind: FileKind, id: string) =>
  queryOptions({
    queryKey: fileImportKeys.batch(kind, id),
    queryFn: ({ signal }) => {
      const init = { signal, params: { path: { batchId: id } } };
      return kind === 'live'
        ? unwrap(() => api.GET('/api/v1/interfaces/batches/{batchId}', init))
        : unwrap(() => api.GET('/api/v1/interfaces/test-batches/{batchId}', init));
    },
    // Not after a read that failed either: the last counts stay, and a read every two seconds for ever would not help.
    refetchInterval: ({ state }) =>
      state.data?.finished === false && state.status !== 'error' && state.dataUpdateCount < batchPolls
        ? batchPollMs
        : false,
  });

/**
 * Whether the page is still open, for what comes back after a long upload: who left meanwhile is not brought back, and who
 * stayed gets the result, also if the form went from the page (its connection was paused).
 */
export function useIsOpen() {
  const isOpen = useRef(false);
  useEffect(() => {
    isOpen.current = true;
    return () => {
      isOpen.current = false;
    };
  }, []);
  return isOpen;
}

/** The file goes as it is, with its own type: the server takes no form for it. */
export function uploadFile(kind: FileKind, connectionId: string, file: Blob, contentType: string) {
  const init = {
    params: { path: { id: connectionId } },
    body: file as unknown as string,
    bodySerializer: (body: unknown) => body as BodyInit,
    headers: { 'Content-Type': contentType },
  };
  return kind === 'live'
    ? unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/files', init))
    : unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/test-files', init));
}

/** InterfaceFileLimits.DayFile, for a connection in test, which the list of live ones does not name. */
export const dayFileMaxBytes = 8 * 1024 * 1024;

export function dayFileProblem(file: File, maxBytes: number): string | undefined {
  if (!sampleContentType(file)) return 'Choose a CSV, JSON or XML file.';
  if (file.size === 0) return 'This file is empty.';
  if (file.size > maxBytes) return `A file is at most ${formatSize(maxBytes)}. Export fewer calls at a time.`;
  return undefined;
}

export const heldBecause: Record<Exclude<HeldCause, 'None'>, string> = {
  UnmatchedCode: 'a code nobody has matched',
  RequiredFieldMissing: 'a field every call needs is empty',
  ValueNotRead: 'a value could not be read, such as a date in another format',
  NoMapping: 'the fields are not matched to ours',
  Unreadable: 'not readable',
  ConnectorCannotRead: 'not something the connector can read',
  ConnectionRetired: 'the connection is retired',
  ContentGone: 'the content is no longer kept',
  NotApplied: 'could not be applied',
};

/** What to do about each cause: once it is put right they are processed again, from the messages page or by the same upload. */
const again = 'then have them processed again under Interfaces, or upload the same file again.';
const putRight: Partial<Record<HeldCause, string>> = {
  UnmatchedCode: `Match the codes, ${again}`,
  RequiredFieldMissing: 'Correct the calls in dispatch, or match another field, then upload the file again.',
  ValueNotRead: `Correct how the field is matched, ${again}`,
  NoMapping: `Match the fields, ${again}`,
};

export interface OutcomeLine {
  key: string;
  count: number;
  text: string;
  /** What a person has to do about them, when something. */
  toDo?: string | undefined;
  needsPerson: boolean;
}

/** What each count means, those that need a person first. */
export function outcomeLines(counts: readonly BatchCount[]): OutcomeLine[] {
  return counts
    .filter((c) => c.messages > 0)
    .map((c) => {
      const cause = c.heldCause && c.heldCause !== 'None' ? c.heldCause : undefined;
      const line = { key: `${c.outcome} ${cause ?? ''}`, count: c.messages, needsPerson: false };
      switch (c.outcome) {
        case 'Held':
          return {
            ...line,
            needsPerson: true,
            text: `held: ${cause ? heldBecause[cause] : 'a person must look'}`,
            toDo: cause && putRight[cause],
          };
        case 'Failed':
          return {
            ...line,
            needsPerson: true,
            text: 'failed because of a problem on our side',
            toDo: 'Have them processed again under Interfaces, or upload the same file again. If they fail again, tell your administrator.',
          };
        case 'Waiting':
          return { ...line, text: 'waiting to be worked through' };
        case 'Stored':
          return { ...line, text: 'added to the calls, or brought up to date' };
        case 'Suggested':
          return { ...line, text: 'stored, with something to review' };
        case 'Superseded':
          return { ...line, text: 'older than what dispatch sent since, so left as they are' };
        case 'Duplicate':
          return { ...line, text: 'received before with nothing new to say. One that was held then is still held' };
        case 'Skipped':
          return { ...line, text: 'left out, as the code matching says' };
        case 'Tested':
          return { ...line, text: 'read and matched. Nothing was added: this is a test' };
      }
    })
    .sort((a, b) => Number(b.needsPerson) - Number(a.needsPerson));
}
