// Keeps the HTTP client (api/client.ts) and the record locks that screens edit under in step, with no code in a screen:
//  - Lock refusals: every failed request is reported here, so the lock learns that it is gone whichever request found
//    out (the screen's save, a lifecycle action) and the banner says who took it over, when and why.
//  - Writes under a lock: while a screen edits a record (useRecordLock), any other write about that record waits for
//    the lock to be confirmed (renewed) and is not sent if that is refused or gets no answer, except a sub-path the area
//    says the server writes without the lock (a warrant's history, `writesWithoutLock`). Names, locations and Draft incidents may be
//    saved without the lock while nobody holds it, so once a user who took the lock over has saved and released it,
//    the server would accept the former holder's save and put their stale values over the new ones.
import type { ApiProblem } from '../api/problems';

type Listener = (path: string, problem: ApiProblem) => void;
/** Confirms the lock is still held; resolves with the refusal, or the failure to get an answer, when it cannot. */
type Confirm = () => Promise<unknown>;

const listeners = new Set<Listener>();
/** A record's sub-path (`/confirmations`) that the server writes without the edit lock, so a write there never waits. */
type WithoutLock = (subPath: string) => boolean;

const held = new Set<{ recordPath: string; confirm: Confirm; withoutLock: WithoutLock | undefined }>();
const editingListeners = new Set<() => void>();

function editingChanged() {
  for (const listener of [...editingListeners]) listener();
}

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

  /**
   * While a screen edits under the record's lock; returns the function to call when editing ends. `withoutLock` names
   * the record's sub-paths the server writes without the lock (a warrant's history, D26): those are never held up.
   */
  holdWhileEditing(recordPath: string, confirm: Confirm, withoutLock?: WithoutLock): () => void {
    const entry = { recordPath, confirm, withoutLock };
    held.add(entry);
    editingChanged();
    return () => {
      held.delete(entry);
      editingChanged();
    };
  },

  /** True while a screen on this page edits under a record lock (classic B0, D16 and D17: the tab is editing). */
  editing(): boolean {
    return held.size > 0;
  },

  /** Listens for editing under a lock starting or ending; returns the function that stops listening. */
  subscribeEditing(listener: () => void): () => void {
    editingListeners.add(listener);
    return () => {
      editingListeners.delete(listener);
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
      if (entry.withoutLock?.(path.slice(entry.recordPath.length))) continue;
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
