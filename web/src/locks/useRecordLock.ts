// Editing a record under its lock, as the Blazor record pages did (ArrestDetails.razor, the last, until classic retirement B11b), over the API's lock routes
// (POST /{id}/lock, POST /{id}/lock/renew, DELETE /{id}/lock). See Documents/specs/frontend-shell.md, "Server data and
// record locks":
//  - Modify acquires; Save and Release are the screen's; the server decides who may hold the lock.
//  - The lock is renewed on the user's input, at most once a third of the agency's timeout, never on a timer alone,
//    so an abandoned screen lets its lock lapse.
//  - A visible countdown, an announced warning a minute before expiry with "Keep editing", and at expiry the screen
//    leaves edit mode but keeps the unsaved values (WCAG 2.2.1).
//  - Locks belong to the user, not the tab. Leaving or closing a tab releases the lock only if this tab acquired it
//    and no other tab of this browser is editing the same record; the timeout is what guarantees release.
//  - Take-over (issue #127, POST /{id}/lock/take-over with a reason) moves another user's live lock to this user, then
//    editing starts from the newest read. The former holder finds out on their next save, renew or release: a write
//    about the record first renews the lock (lockEvents.ts), and any request about it that the server refuses for the
//    lock ends editing here, with the refusal, which says who took the lock, when and why (`takenOver`).
import { useCallback, useEffect, useRef, useState } from 'react';
import { activeAgencyHeaders, cachedAntiforgeryToken } from '../api/client';
import { ApiProblem, ProblemCodes, type LockTakenOver } from '../api/problems';
import { isAboutRecord, lockEvents } from './lockEvents';
import { recordPathOf, takeOverRouteFor, type TakeOverRoute } from './takeOverRoutes';

export interface LockRoutes {
  acquire: () => Promise<unknown>;
  renew: () => Promise<unknown>;
  release: () => Promise<unknown>;
  /** The release route's URL, for the keepalive request sent while the page unloads. */
  releaseUrl: string;
  /**
   * Takes another user's lock over with a reason. Optional: by default it is the API's take-over route next to
   * `releaseUrl` (takeOverRoutes.ts), where the API has one for the record type.
   */
  takeOver?: TakeOverRoute;
  /**
   * The record's sub-paths (`/confirmations`, `/status/{id}/withdraw`) the server writes without the edit lock, such as
   * a warrant's history (D26): while this user edits, a write there goes out without first renewing the lock.
   */
  writesWithoutLock?: (subPath: string) => boolean;
  /**
   * Takes the free lock with the reason the user gave, where taking it needs one (an approved incident report opens an
   * amendment, roadmap 1.1). Optional: when set, a take-over that finds the lock free takes it this way, not plainly, so
   * the reason the user typed is not dropped. Refused while someone holds the lock, it must answer as `acquire` does: the
   * lock conflict naming the holder.
   */
  acquireWithReason?: (reason: string) => Promise<unknown>;
}

export type LockMode = 'view' | 'acquiring' | 'editing' | 'lapsed' | 'lost';

/** Takes the lock in place of the routes' acquire (`startEditing`). */
type Acquire = () => Promise<unknown>;

export interface RecordLockState {
  mode: LockMode;
  /** Seconds until the lock lapses without input, while editing. */
  secondsLeft: number;
  /** True in the last minute before the lock lapses. */
  expiring: boolean;
  /** The refusal that ended editing or prevented it (a 409 names the holder, and says whether to offer take-over). */
  problem: ApiProblem | undefined;
  /** While the lock is lost: who took it over, when and why, when that is what ended editing. */
  takenOver: LockTakenOver | undefined;
  /**
   * Modify: takes the lock. Refused from `lost` after a take-over (stopEditing first). After an edit that ended
   * unsaved (`lapsed`, `lost`) it renews first, so a take-over meanwhile ends in `lost` with `takenOver` instead; a
   * refusal there stays in that mode, with the refusal as `problem`. `acquire` takes the lock another way where the
   * record needs it (an approved incident report opens an amendment with a reason, 1.1 PR 3): everything around the
   * acquire (the broadcast, renewal, release on leaving, the lapse handling) is the same. It is sent after a renewal
   * that finds the lock still this user's too, so what it records is not dropped; and only its refusals of the lock are
   * kept as `problem` (a refused reason, or a failure to get an answer, is the caller's to show).
   */
  startEditing: (acquire?: Acquire) => Promise<boolean>;
  /**
   * Releases the lock and leaves edit mode. Never throws: a release the server refuses because the lock was taken
   * over leaves the lock lost (with `takenOver`); any other failure leaves the lock to lapse. Outside edit mode
   * (lost, lapsed) nothing is held, so it only leaves that state.
   */
  stopEditing: () => Promise<void>;
  /** Call on every user input while editing. Renews when a third of the timeout has passed. */
  noteActivity: () => void;
  /** Renews now (the warning's "Keep editing"). */
  keepEditing: () => Promise<void>;
  /** After a save that released the lock on the server, or after the record left edit mode some other way. */
  markReleased: () => void;
  /**
   * Takes over the lock `holderId` holds, with the reason the user gave. The lock is asked for first: free, it is
   * simply taken (`'acquired'`); held by someone other than `holderId`, nothing is taken over and that refusal, naming
   * the holder now, is thrown. The take-over names `holderId` too, so the API refuses it if the lock changed hands in
   * between. Then it edits from the newest read: it
   * waits for `onLockChanged` when that returns a promise, and for `waitForNewestRead()`, which LockBanner resolves
   * once the record on screen shows this user holding the lock; if that fails, the lock is let go and the failure
   * thrown. A refusal is thrown too: a 400 `validation` belongs to the reason field; any other is also kept as
   * `problem` and the record is read again. Undefined where the API has no take-over route for this record type.
   */
  takeOver:
    | ((
        reason: string,
        holderId: string,
        waitForNewestRead?: () => Promise<unknown>,
      ) => Promise<'taken-over' | 'acquired'>)
    | undefined;
}

const channelName = 'authority-records-locks';

/** A failure worth trying again as it is (rate limited, the server or a proxy failing), not a refusal. */
export function isTransient(error: unknown): boolean {
  return error instanceof ApiProblem && (error.status === 429 || error.status >= 500);
}

/**
 * The server's answer that a lock step may not be done (a 4xx), as against a failure to get an answer. A locked session
 * (401 `session-locked`, roadmap 1.5) is not a refusal of the lock: like being offline, editing goes on under the lock
 * screen, lapses by its own timeout, and the lock is renewed again after the unlock.
 */
function isRefusal(error: unknown): error is ApiProblem {
  return (
    error instanceof ApiProblem &&
    error.status >= 400 &&
    error.status < 500 &&
    !isTransient(error) &&
    error.code !== ProblemCodes.sessionLocked
  );
}

/** What a renewal came to: nothing (renewed), the server's refusal, or a failure to reach it. */
interface RenewOutcome {
  refused?: ApiProblem;
  failed?: unknown;
}

/** A lock step that got no answer, shown as a problem: the banner's messages show problems. */
function unreachable(): ApiProblem {
  return new ApiProblem(0, {
    code: 'unreachable',
    detail: 'The server could not be reached, so it could not say whether your lock was taken over. Try again.',
  });
}
const warningSeconds = 60;

type LockMessage = { type: 'editing' | 'stopped' | 'who-edits'; recordKey: string; tabId: string };

/**
 * @param onLockChanged Called after the lock is taken, released or lost, so the screen can read the record again
 * (its isLocked and lockedByUserId change). Return the re-read's promise (`queryClient.invalidateQueries(...)`) so
 * that, after a take-over, editing starts only once the newest version of the record is on screen.
 */
export function useRecordLock(
  recordKey: string,
  timeoutSeconds: number,
  routes: LockRoutes,
  onLockChanged?: () => unknown,
): RecordLockState {
  const [mode, setModeState] = useState<LockMode>('view');
  // The mode as of the last change, for listeners and callbacks that outlive a render.
  const modeRef = useRef<LockMode>('view');
  const setMode = (next: LockMode) => {
    modeRef.current = next;
    setModeState(next);
  };
  const [problem, setProblemState] = useState<ApiProblem>();
  const problemRef = useRef<ApiProblem>(undefined);
  const setProblem = (next: ApiProblem | undefined) => {
    problemRef.current = next;
    setProblemState(next);
  };
  const [now, setNow] = useState(() => Date.now());
  const [expiresAt, setExpiresAt] = useState(0);
  const expiresAtRef = useRef(0);
  const lastRenewAt = useRef(0);
  const renewing = useRef<Promise<RenewOutcome>>(undefined);
  const acquiredHere = useRef(false);
  const liveRecord = useRef<object>(undefined);
  // One id per editor (per screen in a tab), so two editors of the same record, in one tab or two, protect each other.
  const [tabId] = useState(() => Math.random().toString(36).slice(2));
  const otherTabs = useRef(new Set<string>());
  const routesRef = useRef(routes);
  const changedRef = useRef(onLockChanged);
  useEffect(() => {
    routesRef.current = routes;
    changedRef.current = onLockChanged;
  });
  const changed = () => {
    try {
      return Promise.resolve(changedRef.current?.()).catch(() => undefined);
    } catch {
      return Promise.resolve(); // the record is read again on focus anyway
    }
  };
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

  const startEditing = useCallback(
    async (acquire?: Acquire) => {
      const from = modeRef.current;
      // After a take-over of this user's lock, edit again only from the newest version (stopEditing first): a save
      // replaces every field, so the values left on screen would put stale data over the new holder's work.
      if (from === 'lost' && problemRef.current?.problem.takenOver) return false;
      const forRecord = liveRecord.current;
      // The screen was left (or moved to another record) while the lock was asked for: the release on leaving ran before
      // the lock was this tab's, so let go of it here rather than hold it until it lapses.
      const left = () => {
        if (liveRecord.current === forRecord) return false;
        void routesRef.current.release().catch(() => undefined);
        return true;
      };
      setProblem(undefined);
      setMode('acquiring');
      if (from === 'lapsed' || from === 'lost') {
        // Modify again after an edit that ended unsaved: ask first whether the lock was taken over meanwhile (the server
        // says so on a renewal until this user locks the record again). Otherwise, once the new holder has saved and
        // released, this Modify would be granted and the values on screen would be saved over theirs.
        let renewed = false;
        try {
          await routesRef.current.renew();
          renewed = true;
        } catch (error) {
          if (error instanceof ApiProblem && error.problem.takenOver) {
            lose(error);
            return false;
          }
          // The server could not say (offline, 429, 5xx), or did not look (409 `agency-changed`: the session works in
          // another agency, classic B0, D17): taking the free lock now could save the values on screen over someone
          // else's, and would end the server's take-over notice. Stay, and say so.
          if (!isRefusal(error) || error.code === ProblemCodes.agencyChanged) {
            setProblem(error instanceof ApiProblem ? error : unreachable());
            setMode(from);
            return false;
          }
          // Refused without a take-over (the lock lapsed): ask for the lock as usual.
        }
        // Still this user's: carry on editing, or, where the lock is taken another way (an amendment with the reason
        // just given), take it that way too, so the reason is not dropped.
        if (renewed && !acquire) {
          if (left()) return false;
          acquiredHere.current = true;
          announce('editing');
          extend();
          setMode('editing');
          changed();
          return true;
        }
      }
      try {
        await (acquire ?? routesRef.current.acquire)();
        if (left()) return false;
        acquiredHere.current = true;
        announce('editing');
        extend();
        setMode('editing');
        changed();
        return true;
      } catch (error) {
        // Taken another way (`acquire`), the caller shows what is not a refusal of the lock: a refused reason (a 400
        // `validation`) belongs to the field that asked for it, and a failure to get an answer to the dialog that sent it.
        const kept =
          error instanceof ApiProblem && (!acquire || (isRefusal(error) && error.code !== ProblemCodes.validation));
        setProblem(kept ? error : undefined);
        // Modify again after an edit that ended unsaved: stay there, so its values stay protected until the user
        // chooses to show the newest version. Take-over is offered only from a clean view.
        setMode(from === 'lapsed' || from === 'lost' ? from : 'view');
        changed(); // the record may now show who holds the lock
        return false;
      }
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [extend],
  );

  // One renewal at a time, shared by whoever asks. Resolves with the refusal when the server ended editing, or with
  // the failure when it could not say (offline, 429, 5xx): then editing goes on, as the lock may still be ours, but a
  // write waiting on the renewal is not sent (lockEvents.ts), since the server may no longer require the lock for it.
  const renew = useCallback((): Promise<RenewOutcome> => {
    renewing.current ??= (async (): Promise<RenewOutcome> => {
      try {
        await routesRef.current.renew();
        extend();
        return {};
      } catch (error) {
        // Not a refusal of the lock: the session works in another agency than this page (classic B0, D14, D17), so
        // nothing ran. The lock is still this user's, and editing carries on once the session is back in the page's
        // agency, or lapses on its timer.
        if (isRefusal(error) && error.code !== ProblemCodes.agencyChanged) {
          lose(error); // a 4xx: the lock lapsed or was taken over, editing is over
          return { refused: error };
        }
        return { failed: error }; // the next input tries again, and the countdown tells the truth
      }
    })().finally(() => {
      renewing.current = undefined;
    });
    return renewing.current;
  }, [extend, lose]);
  const keepEditing = useCallback(async () => {
    await renew();
  }, [renew]);

  const noteActivity = useCallback(() => {
    if (mode !== 'editing') return;
    if (Date.now() - lastRenewAt.current >= timeoutMs / 3) void renew();
  }, [mode, renew, timeoutMs]);

  const markReleased = useCallback(() => {
    acquiredHere.current = false;
    announce('stopped');
    setProblem(undefined); // a refusal that ended editing is over once the user has left it
    setMode('view');
    changed();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const stopEditing = useCallback(async () => {
    if (modeRef.current !== 'editing') {
      markReleased(); // lost or lapsed: nothing of this user's to release
      return;
    }
    // The release is on its way and outlives the page (sent with keepalive, api/client.ts): leaving now must not send a
    // second one. The other tabs on this record hear now that this one stopped: once it leaves, nothing else tells them.
    acquiredHere.current = false;
    announce('stopped');
    try {
      await routesRef.current.release();
    } catch (error) {
      // Refused for the lock (taken over, or lapsed and taken): say so rather than leave quietly.
      if (error instanceof ApiProblem && error.isLockConflict) {
        lose(error);
        return;
      }
      // Anything else (offline, a proxy error): leave edit mode; the timeout releases the lock.
    }
    markReleased();
    // announce reads the channel ref only, as in lose and markReleased.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [lose, markReleased]);

  const takeOver = useCallback(
    async (
      reason: string,
      holderId: string,
      waitForNewestRead?: () => Promise<unknown>,
    ): Promise<'taken-over' | 'acquired'> => {
      const route = routesRef.current.takeOver ?? takeOverRouteFor(routesRef.current.releaseUrl);
      if (!route) throw new Error('This record type has no take-over route.');
      const forRecord = liveRecord.current;
      const { acquire, acquireWithReason, release } = routesRef.current;
      const refused = (error: unknown) => {
        // A refused reason is the dialog's; a transient failure (429, 5xx) leaves the dialog open to try again.
        if (error instanceof ApiProblem && error.code !== ProblemCodes.validation && !isTransient(error)) {
          // Refused (not allowed, the lock was freed or changed hands meanwhile): the banner says so, and the record is
          // read again so it shows who holds the lock now.
          setProblem(error);
          void changed();
        }
        return error;
      };

      // The take-over route moves whoever's lock it finds, so ask for the lock first: the one the user confirmed
      // taking may have been released, or taken by someone else, since the refusal the dialog was opened from.
      let outcome: 'taken-over' | 'acquired' = 'taken-over';
      try {
        // Where taking the lock needs a reason, the free lock is taken with the one given here.
        await (acquireWithReason ? acquireWithReason(reason) : acquire());
        outcome = 'acquired'; // free after all: no one's lock to take over
      } catch (error) {
        const stillTheirs =
          error instanceof ApiProblem && error.isLockConflict && error.problem.lockedBy?.userId === holderId;
        if (!stillTheirs) throw refused(error);
      }
      if (outcome === 'taken-over') {
        try {
          await route(reason, holderId);
        } catch (error) {
          throw refused(error);
        }
      }
      if (liveRecord.current !== forRecord) {
        // The screen was left (or moved to another record) while the take-over was sent: the release on leaving has
        // already run, so let go of the lock taken here rather than hold it until it lapses.
        void release().catch(() => undefined);
        return outcome;
      }
      if (outcome === 'taken-over') {
        // Lock again at once, as the holder now: the server counts only a lock acquired (not a take-over) as this
        // user locking again, so an older take-over of their own lock would otherwise still be reported to them on a
        // later refusal (GetLockTakeoverNoticeHandler). Refused, someone took the lock in that moment; no answer, the
        // lock is this user's all the same.
        try {
          await acquire();
        } catch (error) {
          if (isRefusal(error)) throw refused(error);
        }
      }
      acquiredHere.current = true;
      announce('editing');
      setProblem(undefined);
      extend();
      // Edit from the newest read: the previous holder may have saved just before, and a save replaces every field.
      try {
        // The wait starts now, once the lock is this user's, so a slow take-over does not use up its time.
        await Promise.all([changed(), waitForNewestRead?.()]);
      } catch (error) {
        // The record could not be read again: hold nothing without a screen to edit it on, and let the user retry.
        acquiredHere.current = false;
        announce('stopped');
        void release().catch(() => undefined);
        void changed();
        throw error;
      }
      if (liveRecord.current !== forRecord) return outcome; // left meanwhile: leaving released the lock
      setMode('editing');
      return outcome;
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [extend],
  );

  // A request about this record that the server refused for the lock while editing (the screen's save, a lifecycle
  // action): editing is over. The lock steps' own refusals are handled where they are sent.
  const recordPath = recordPathOf(routes.releaseUrl);
  useEffect(() => {
    if (!recordPath) return;
    return lockEvents.subscribe((path, problem) => {
      if (modeRef.current !== 'editing') return;
      if (!isAboutRecord(path, recordPath) || isAboutRecord(path, `${recordPath}/lock`)) return;
      lose(problem);
    });
  }, [recordPath, lose]);

  // While editing, another write about this record goes out only once the lock is confirmed (lockEvents.ts).
  const writesWithoutLock = routes.writesWithoutLock;
  useEffect(() => {
    if (mode !== 'editing' || !recordPath) return;
    return lockEvents.holdWhileEditing(
      recordPath,
      async () => {
        const { refused, failed } = await renew();
        return refused ?? failed;
      },
      writesWithoutLock,
    );
  }, [mode, recordPath, renew, writesWithoutLock]);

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

  // Which record this editor is on (undefined once it is left), for a take-over that comes back after that.
  useEffect(() => {
    const current = {};
    liveRecord.current = current;
    return () => {
      if (liveRecord.current === current) liveRecord.current = undefined;
    };
  }, [recordKey]);

  // Leaving the screen or closing the tab releases a lock this tab took, unless another tab is editing the record.
  useEffect(() => {
    const releaseOnExit = () => {
      if (!acquiredHere.current || otherTabs.current.size > 0) return;
      acquiredHere.current = false;
      announce('stopped');
      const token = cachedAntiforgeryToken();
      // Outside the client, so it states the page's agency itself: the server refuses an unsafe request without it from
      // an account in more than one agency, and one stating another agency than the session's (classic B0, D12).
      void fetch(routesRef.current.releaseUrl, {
        method: 'DELETE',
        keepalive: true,
        credentials: 'same-origin',
        headers: { ...(token ? { [token.header]: token.token } : {}), ...activeAgencyHeaders() },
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
  const canTakeOverHere = Boolean(routes.takeOver ?? takeOverRouteFor(routes.releaseUrl));
  return {
    mode,
    secondsLeft,
    expiring: mode === 'editing' && secondsLeft <= warningSeconds,
    problem,
    takenOver: mode === 'lost' ? (problem?.problem.takenOver ?? undefined) : undefined,
    startEditing,
    stopEditing,
    noteActivity,
    keepEditing,
    markReleased,
    takeOver: canTakeOverHere ? takeOver : undefined,
  };
}
