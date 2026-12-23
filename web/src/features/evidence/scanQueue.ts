// The scans of a count on their way to the server (roadmap 1.11, D19 and D20). A scanner reads faster than a request answers, so
// scans wait in a queue sent one batch at a time, in the order scanned: a batch is the scans at the front made in one location,
// up to the server's limit. One that fails stops the queue and stays at its front, to be sent again; the server adds nothing for
// a batch it already has, so a batch whose answer was lost is safe to send twice.
import { useCallback, useEffect, useRef, useState } from 'react';
import { maxPageSize } from './api';
import { recordScans, type ScannedTag } from './inventoryApi';

export interface QueuedScan {
  tag: string;
  locationId: string;
}

/** The batch to send next: the scans at the front made in one location, each tag once. */
export function nextBatch(
  queue: readonly QueuedScan[],
  limit: number = maxPageSize,
): { count: number; tags: string[] } {
  const first = queue[0];
  if (!first) return { count: 0, tags: [] };
  const end = queue.findIndex((s) => s.locationId !== first.locationId);
  const run = queue.slice(0, Math.min(end === -1 ? queue.length : end, limit));
  return { count: run.length, tags: [...new Set(run.map((s) => s.tag))] };
}

export interface ScanQueue {
  /** Scans not yet recorded, the one being sent included. */
  waiting: number;
  /** Why the queue has stopped, until it is tried again or dropped. */
  problem: unknown;
  add: (scans: QueuedScan[]) => void;
  retry: () => void;
  /** Gives up on every scan not recorded. */
  drop: () => void;
}

/** Sends a count's scans in order; `onRecorded` hears what the count says of each tag of a batch, and where it was scanned. */
export function useScanQueue(
  inventoryId: string,
  onRecorded: (tags: ScannedTag[], locationId: string) => void,
): ScanQueue {
  const [queue, setQueue] = useState<QueuedScan[]>([]);
  const [problem, setProblem] = useState<unknown>();
  const sending = useRef(false);
  const heard = useRef(onRecorded);
  useEffect(() => {
    heard.current = onRecorded;
  });
  useEffect(() => {
    const first = queue[0];
    if (!first || sending.current || problem !== undefined) return;
    const { count, tags } = nextBatch(queue);
    sending.current = true;
    recordScans(inventoryId, first.locationId, tags).then(
      (result) => {
        sending.current = false;
        setQueue((q) => q.slice(count));
        heard.current(result.tags, first.locationId);
      },
      (e: unknown) => {
        sending.current = false;
        setProblem(e);
      },
    );
  }, [inventoryId, queue, problem]);
  return {
    waiting: queue.length,
    problem,
    add: useCallback((scans) => setQueue((q) => [...q, ...scans]), []),
    retry: useCallback(() => setProblem(undefined), []),
    drop: useCallback(() => {
      setQueue([]);
      setProblem(undefined);
    }, []),
  };
}
