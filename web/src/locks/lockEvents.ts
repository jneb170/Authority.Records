// Keeps the HTTP client (api/client.ts) and the record locks that screens edit under in step, with no code in a screen:
//  - Lock refusals: every failed request is reported here, so the lock learns that it is gone whichever request found
//    out (the screen's save, a lifecycle action) and the banner says who took it over, when and why.
//  - Writes under a lock: while a screen edits a record (useRecordLock), any other write about that record waits for
//    the lock to be confirmed (renewed) and is not sent if that is refused or gets no answer. Names, locations and Draft incidents may be
//    saved without the lock while nobody holds it, so once a user who took the lock over has saved and released it,
//    the server would accept the former holder's save and put their stale values over the new ones.
import type { ApiProblem } from '../api/problems';

type Listener = (path: string, problem: ApiProblem) => void;
/** Confirms the lock is still held; resolves with the refusal, or the failure to get an answer, when it cannot. */
type Confirm = () => Promise<unknown>;

const listeners = new Set<Listener>();
const held = new Set<{ recordPath: string; confirm: Confirm }>();

export const lockEvents = {
  /** Called by the HTTP client for every failed request; only lock refusals (409 `record.lock*`) go further. */
  reportProblem(problem: ApiProblem, url: string) {
    if (!problem.isLockConflict || listeners.size === 0) return;
    const path = pathOf(url);
    if (!path) return;
    for (const listener of [...listeners]) listener(path, problem);
  },

  /** Listens for lock refusals; returns the function that stops listening. */
  subscribe(listener: Listener): () => void {
    listeners.add(listener);
    return () => {
      listeners.delete(listener);
    };
  },

  /** While a screen edits under the record's lock; returns the function to call when editing ends. */
  holdWhileEditing(recordPath: string, confirm: Confirm): () => void {
    const entry = { recordPath, confirm };
    held.add(entry);
    return () => {
      held.delete(entry);
    };
  },

  /**
   * Called by the HTTP client before every unsafe request: a write about a record edited under a lock goes out only
   * once the lock is confirmed, and throws the lock's refusal instead. The lock's own steps are not held up.
   */
  async confirmBeforeWrite(url: string): Promise<void> {
    const path = pathOf(url);
    if (!path) return;
    for (const entry of [...held]) {
      if (!isAboutRecord(path, entry.recordPath) || isAboutRecord(path, `${entry.recordPath}/lock`)) continue;
      const refusal = await entry.confirm();
      if (refusal !== undefined) throw refusal;
    }
  },
};

/** True when `path` is the record at `recordPath` or one of its sub-resources (`/close`, `/narratives`). */
export function isAboutRecord(path: string, recordPath: string): boolean {
  return path === recordPath || path.startsWith(`${recordPath}/`);
}

function pathOf(url: string): string {
  try {
    return new URL(url, window.location.origin).pathname;
  } catch {
    return '';
  }
}
