// Editing a record under its lock, as the Blazor record pages do (IncidentDetails.razor), over the API's lock routes
// (POST /{id}/lock, POST /{id}/lock/renew, DELETE /{id}/lock). See Documents/specs/frontend-shell.md, "Server data and
// record locks":
//  - Modify acquires; Save and Release are the screen's; the server decides who may hold the lock.
//  - The lock is renewed on the user's input, at most once a third of the agency's timeout, never on a timer alone,
//    so an abandoned screen lets its lock lapse.
//  - A visible countdown, an announced warning a minute before expiry with "Keep editing", and at expiry the screen
//    leaves edit mode but keeps the unsaved values (WCAG 2.2.1).
//  - Locks belong to the user, not the tab. Leaving or closing a tab releases the lock only if this tab acquired it
//    and no other tab of this browser is editing the same record; the timeout is what guarantees release.
import { useCallback, useEffect, useRef, useState } from 'react';
import { cachedAntiforgeryToken } from '../api/client';
import { ApiProblem } from '../api/problems';

export interface LockRoutes {
  acquire: () => Promise<unknown>;
  renew: () => Promise<unknown>;
  release: () => Promise<unknown>;
  /** The release route's URL, for the keepalive request sent while the page unloads. */
  releaseUrl: string;
}

export type LockMode = 'view' | 'acquiring' | 'editing' | 'lapsed' | 'lost';

export interface RecordLockState {
  mode: LockMode;
  /** Seconds until the lock lapses without input, while editing. */
  secondsLeft: number;
  /** True in the last minute before the lock lapses. */
  expiring: boolean;
  /** The refusal that ended editing or prevented it (a 409 names the holder). */
  problem: ApiProblem | undefined;
  startEditing: () => Promise<boolean>;
  /** Releases the lock and leaves edit mode. */
  stopEditing: () => Promise<void>;
  /** Call on every user input while editing. Renews when a third of the timeout has passed. */
  noteActivity: () => void;
  /** Renews now (the warning's "Keep editing"). */
  keepEditing: () => Promise<void>;
  /** After a save that released the lock on the server, or after the record left edit mode some other way. */
  markReleased: () => void;
}

const channelName = 'authority-records-locks';
const warningSeconds = 60;

type LockMessage = { type: 'editing' | 'stopped' | 'who-edits'; recordKey: string; tabId: string };

/**
 * @param onLockChanged Called after the lock is taken, released or lost, so the screen can read the record again
 * (its isLocked and lockedByUserId change).
 */
export function useRecordLock(
  recordKey: string,
  timeoutSeconds: number,
  routes: LockRoutes,
  onLockChanged?: () => void,
): RecordLockState {
  const [mode, setMode] = useState<LockMode>('view');
  const [problem, setProblem] = useState<ApiProblem>();
  const [now, setNow] = useState(() => Date.now());
  const [expiresAt, setExpiresAt] = useState(0);
  const expiresAtRef = useRef(0);
  const lastRenewAt = useRef(0);
  const renewing = useRef(false);
  const acquiredHere = useRef(false);
  // One id per editor (per screen in a tab), so two editors of the same record, in one tab or two, protect each other.
  const [tabId] = useState(() => Math.random().toString(36).slice(2));
  const otherTabs = useRef(new Set<string>());
  const routesRef = useRef(routes);
  const changedRef = useRef(onLockChanged);
  useEffect(() => {
    routesRef.current = routes;
    changedRef.current = onLockChanged;
  });
  const changed = () => changedRef.current?.();
  const timeoutMs = Math.max(5, timeoutSeconds) * 1000;

  // Tab coordination: which other tabs of this browser are editing the same record.
  const channel = useRef<BroadcastChannel>(undefined);
  useEffect(() => {
    if (typeof BroadcastChannel === 'undefined') return;
    otherTabs.current.clear(); // a new record: nobody known to be editing it yet
    const c = new BroadcastChannel(channelName);
    channel.current = c;
    c.onmessage = (event: MessageEvent<LockMessage>) => {
      const m = event.data;
      if (m.recordKey !== recordKey || m.tabId === tabId) return;
      if (m.type === 'editing') otherTabs.current.add(m.tabId);
      else if (m.type === 'stopped') otherTabs.current.delete(m.tabId);
      else if (m.type === 'who-edits' && acquiredHere.current)
        c.postMessage({ type: 'editing', recordKey, tabId } satisfies LockMessage);
    };
    c.postMessage({ type: 'who-edits', recordKey, tabId } satisfies LockMessage);
    return () => {
      // React runs this cleanup before the release-on-leave one below, so tell the other editors here, while the
      // channel is still open, that this one has stopped. The set of other editors is kept: that cleanup needs it.
      if (acquiredHere.current) c.postMessage({ type: 'stopped', recordKey, tabId } satisfies LockMessage);
      c.close();
      channel.current = undefined;
    };
  }, [recordKey, tabId]);

  const announce = (type: 'editing' | 'stopped') =>
    channel.current?.postMessage({ type, recordKey, tabId } satisfies LockMessage);

  const extend = useCallback(() => {
    lastRenewAt.current = Date.now();
    expiresAtRef.current = Date.now() + timeoutMs;
    setExpiresAt(expiresAtRef.current);
    setNow(Date.now());
  }, [timeoutMs]);

  const lose = useCallback((error: unknown) => {
    acquiredHere.current = false;
    announce('stopped');
    setProblem(error instanceof ApiProblem ? error : undefined);
    setMode('lost');
    changed();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const startEditing = useCallback(async () => {
    setProblem(undefined);
    setMode('acquiring');
    try {
      await routesRef.current.acquire();
      acquiredHere.current = true;
      announce('editing');
      extend();
      setMode('editing');
      changed();
      return true;
    } catch (error) {
      setProblem(error instanceof ApiProblem ? error : undefined);
      setMode('view');
      changed(); // the record may now show who holds the lock
      return false;
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [extend]);

  const renew = useCallback(async () => {
    if (renewing.current) return;
    renewing.current = true;
    try {
      await routesRef.current.renew();
      extend();
    } catch (error) {
      // The server refused (a 4xx: the lock lapsed or was taken over): editing is over. A network failure or a 5xx from
      // the proxy is not a refusal: the lock may still be ours, so keep editing; the next input tries again and the
      // countdown tells the truth.
      if (error instanceof ApiProblem && error.status >= 400 && error.status < 500) lose(error);
    } finally {
      renewing.current = false;
    }
  }, [extend, lose]);

  const noteActivity = useCallback(() => {
    if (mode !== 'editing') return;
    if (Date.now() - lastRenewAt.current >= timeoutMs / 3) void renew();
  }, [mode, renew, timeoutMs]);

  const markReleased = useCallback(() => {
    acquiredHere.current = false;
    announce('stopped');
    setMode('view');
    changed();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const stopEditing = useCallback(async () => {
    try {
      await routesRef.current.release();
    } finally {
      markReleased();
    }
  }, [markReleased]);

  // The countdown, while editing. At zero the server has let the lock go: leave edit mode, keep the values.
  useEffect(() => {
    if (mode !== 'editing') return;
    const timer = window.setInterval(() => {
      setNow(Date.now());
      if (Date.now() >= expiresAtRef.current) {
        acquiredHere.current = false;
        announce('stopped');
        setMode('lapsed');
        changed();
      }
    }, 1000);
    return () => window.clearInterval(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mode]);

  // Leaving the screen or closing the tab releases a lock this tab took, unless another tab is editing the record.
  useEffect(() => {
    const releaseOnExit = () => {
      if (!acquiredHere.current || otherTabs.current.size > 0) return;
      acquiredHere.current = false;
      announce('stopped');
      const token = cachedAntiforgeryToken();
      void fetch(routesRef.current.releaseUrl, {
        method: 'DELETE',
        keepalive: true,
        credentials: 'same-origin',
        headers: token ? { [token.header]: token.token } : {},
      }).catch(() => undefined);
    };
    window.addEventListener('pagehide', releaseOnExit);
    return () => {
      window.removeEventListener('pagehide', releaseOnExit);
      releaseOnExit();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [recordKey]);

  const secondsLeft = mode === 'editing' ? Math.max(0, Math.ceil((expiresAt - now) / 1000)) : 0;
  return {
    mode,
    secondsLeft,
    expiring: mode === 'editing' && secondsLeft <= warningSeconds,
    problem,
    startEditing,
    stopEditing,
    noteActivity,
    keepEditing: renew,
    markReleased,
  };
}
