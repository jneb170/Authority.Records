// The idle lock in the React shell (roadmap 1.5, D4, D5): the user's input is reported to the server at most once a
// minute, the lock screen covers the page once the session has locked (layout/LockScreen.tsx, PR 3b), and the warnings
// come two minutes before the lock and 15 and 5 minutes before the absolute limit (layout/SessionWarning.tsx).
//
// The server decides; the page follows. Its lock and end times come from GET /api/v1/auth/session, timed from the
// server's clock (the offset to nowUtc), never the workstation's: a clock five minutes slow would lock five minutes late.
// One timer wakes the page at the next of those moments and asks the server there (activity in another tab may have
// moved the lock); nothing polls while the user is idle. A read that fails is asked again within a minute; once the lock
// time has passed with the server out of reach the page is covered, and once the end has passed it shows sign-in. When
// the page is shown again (visibilitychange, pageshow, focus), or the user's input comes past the lock time, it decides
// first by itself, covering at once when the lock time has passed (a hidden tab's timers slow, a sleeping device's stop,
// and a page from the back-forward cache runs none), and then asks the server, which uncovers it if the session is not
// locked. A lock, unlock or activity announced by another tab is a reason to ask, never the answer. Never counted as
// activity: the status read, a timer, a refetch.
//
// The page under the cover keeps its state and unsaved work; nothing is cleared or replayed until the unlock.
import { useSyncExternalStore } from 'react';
import { api, unwrap } from '../api/client';
import { ApiProblem, ProblemCodes } from '../api/problems';
import type { components } from '../api/schema.gen';
import { utcInstant } from '../time/zonedTime';
import { sessionEvents } from './sessionEvents';

export type SessionStatus = components['schemas']['SessionStatusResponse'];

/** How often input is reported at most, and how long a failed read waits before it is asked again. */
export const activityIntervalMs = 60_000;

/** The warning before the lock (fixed, not a setting: the spec's "What CJIS fixes, and what an agency may choose"). */
export const lockWarningMs = 2 * 60_000;

/** The warnings before the absolute limit, largest first (fixed, as above). */
export const endWarningsMs = [15 * 60_000, 5 * 60_000] as const;

/**
 * The longest any agency's idle lock can be (CJIS AC-11, the setting's maximum): until the server has given a lock time,
 * the page covers itself this long after it started, so a page that never reached the server still covers.
 */
export const longestIdleLockMs = 30 * 60_000;

/** How long the read at the lock time may take before the page covers itself by its own arithmetic. */
export const lockReadGraceMs = 3_000;

/** How long a status read may take before it counts as unanswered (the server out of reach). */
export const statusReadTimeoutMs = 15_000;

const inputEvents = ['keydown', 'pointerdown', 'pointermove', 'wheel', 'touchstart'] as const;

/** How a locked session unlocks, as the server said (GET session). */
export interface UnlockInfo {
  /** The password and an authenticator or recovery code: inactivity reached 30 minutes (D5). */
  needsCode: boolean;
  /** A demo-button session: "Continue", no password (D16). */
  demo: boolean;
  /** False when nothing on the lock screen can unlock it (no second factor past 30 minutes, the demo off). */
  canUnlock: boolean;
}

/** What the shell shows of the idle lock. */
export interface SessionLockView {
  /** The cover is up: the page is hidden and inert behind the lock screen. */
  locked: boolean;
  /** How the session unlocks, once the server has said since the cover went up; undefined while it is asked. */
  unlock: UnlockInfo | undefined;
  /** Covered by the page's own arithmetic, and the server could not be reached to say more. */
  unreachable: boolean;
  /** The minutes left when the warning before the lock became due; undefined when it is not due. */
  lockWarningMinutes: number | undefined;
  /** The absolute limit and the minutes left when its latest warning became due; undefined when none is due. */
  endWarning: { endsAtUtc: string; minutes: number } | undefined;
}

const openView: SessionLockView = {
  locked: false,
  unlock: undefined,
  unreachable: false,
  lockWarningMinutes: undefined,
  endWarning: undefined,
};

// ----- The view, outside React so the HTTP client's news can change it ------------------------------------------------

let view: SessionLockView = openView;
const viewListeners = new Set<() => void>();
// Whose session the cover is up for: a shell mounted again for the same user keeps it until the server answers.
let lockedFor: string | undefined;

function setView(next: SessionLockView) {
  if (
    next.locked === view.locked &&
    next.unlock?.needsCode === view.unlock?.needsCode &&
    next.unlock?.demo === view.unlock?.demo &&
    next.unlock?.canUnlock === view.unlock?.canUnlock &&
    next.unreachable === view.unreachable &&
    next.lockWarningMinutes === view.lockWarningMinutes &&
    next.endWarning?.endsAtUtc === view.endWarning?.endsAtUtc &&
    next.endWarning?.minutes === view.endWarning?.minutes
  )
    return;
  view = next;
  viewListeners.forEach((listener) => listener());
}

function subscribe(listener: () => void) {
  viewListeners.add(listener);
  return () => viewListeners.delete(listener);
}

/** The idle lock as the shell shows it now. */
export function sessionLockView(): SessionLockView {
  return view;
}

/** The idle lock as the shell shows it, kept current. */
export function useSessionLock(): SessionLockView {
  return useSyncExternalStore(subscribe, sessionLockView);
}

/**
 * The router's first blocker (main.tsx): while the cover is up for a signed-in user, the app does not navigate (the
 * browser's Back and Forward included), so nothing behind the cover moves, and no screen's "Leave without saving?"
 * dialog opens over the lock screen. Signed out (the end, "Sign out"), the way to sign-in is open. Never asks on
 * closing the tab.
 */
export const lockedNavigationBlocker = {
  blockerFn: () => view.locked && sessionEvents.currentUserId !== undefined,
  enableBeforeUnload: false,
};

interface Controller {
  unlock: (password: string | null, code: string | null) => Promise<void>;
  staySignedIn: () => void;
  check: () => void;
  /** Covered, or past the lock time this page holds. */
  holds: () => boolean;
}

let controller: Controller | undefined;

/**
 * Unlocks the session (POST /api/v1/auth/reauthenticate, D5): the password, and the code once inactivity reached 30
 * minutes; neither for a demo-button session. Throws the server's refusal for the lock screen to show.
 */
export function unlockSession(password: string | null, code: string | null): Promise<void> {
  return controller ? controller.unlock(password, code) : Promise.reject(new Error('The session has ended.'));
}

/** "Stay signed in" on the warning before the lock: the press is the user's activity, reported now. */
export function staySignedIn() {
  controller?.staySignedIn();
}

/** Asks the server again (the lock screen's "Try again" when it could not be reached). */
export function checkSessionLock() {
  controller?.check();
}

/**
 * The page is covered, or its lock time has passed (it will cover itself when shown): what it holds stays under the
 * cover, and the lock decides with the server (main.tsx, a page restored from the back-forward cache).
 */
export function sessionLockHolds(): boolean {
  return view.locked || (controller?.holds() ?? false);
}

// ----- The lock -------------------------------------------------------------------------------------------------------

/** What the lock depends on, replaceable in tests. */
export interface SessionLockDeps {
  now: () => number;
  readStatus: () => Promise<SessionStatus>;
  reportActivity: () => Promise<void>;
  reauthenticate: (password: string | null, code: string | null) => Promise<SessionStatus>;
  /** The absolute limit passed with the server out of reach: the shell clears its cache and shows sign-in. */
  ended: () => void;
  /**
   * Before the cover comes down: is the session still this page's user's? Someone else may have signed in on this
   * browser meanwhile (the classic unlock page's "Sign in as someone else"), and the server's "active" is then theirs.
   * When not, the page is signed out (its cache cleared) or reloads instead.
   */
  sameUser: () => Promise<boolean>;
  setTimer: (callback: () => void, ms: number) => unknown;
  clearTimer: (handle: unknown) => void;
}

const defaultDeps: SessionLockDeps = {
  now: () => Date.now(),
  readStatus: () => unwrap(() => api.GET('/api/v1/auth/session', { signal: AbortSignal.timeout(statusReadTimeoutMs) })),
  reportActivity: async () => {
    await unwrap(() => api.POST('/api/v1/auth/session/activity'));
  },
  reauthenticate: (password, code) =>
    unwrap(() => api.POST('/api/v1/auth/reauthenticate', { body: { password, code } })),
  ended: () => sessionEvents.sessionEnded(),
  sameUser: () => sessionEvents.sameUserStillSignedIn(),
  setTimer: (callback, ms) => window.setTimeout(callback, ms),
  clearTimer: (handle) => window.clearTimeout(handle as number),
};

const isSessionLocked = (error: unknown) => error instanceof ApiProblem && error.code === ProblemCodes.sessionLocked;

/** Starts the lock for the signed-in user. Returns the way to stop it (the shell unmounting, a sign-out). */
export function startSessionLock(overrides: Partial<SessionLockDeps> = {}): () => void {
  const deps = { ...defaultDeps, ...overrides };
  let running = true;
  let offsetMs = 0; // server time minus this browser's
  // In server time. Until the server says, the longest lock any agency may have from now (the offset is still 0).
  let lockAtMs: number | undefined = deps.now() + longestIdleLockMs;
  let endsAtMs: number | undefined; // in server time
  let endsAtUtc: string | undefined;
  let timer: unknown;
  let failed = false; // the last read got no answer
  let lastReportedAt = Number.NEGATIVE_INFINITY;
  let reporting = false;
  let lockWarned: number | undefined; // the lock time the warning before it was shown for
  let endWarned: number | undefined; // the largest warning before the end not yet passed, once shown
  let unlocks = 0; // counts the unlocks made here, so a read answered before one is not taken after it
  let unlockedAt = Number.NEGATIVE_INFINITY; // when the last unlock here was answered, in this browser's time
  let graceTimer: unknown; // the read at the lock time, if it takes longer than `lockReadGraceMs`

  const serverNow = () => deps.now() + offsetMs;
  const lockPassed = () => lockAtMs !== undefined && serverNow() >= lockAtMs;
  const endPassed = () => endsAtMs !== undefined && serverNow() >= endsAtMs;

  /** Covers the page: with how it unlocks once the server has said, or as unreachable. */
  const cover = (unlock: UnlockInfo | undefined, unreachable: boolean) => {
    const confirmedNow = unlock !== undefined && view.unlock === undefined;
    lockedFor = sessionEvents.currentUserId;
    setView({ ...view, locked: true, unlock, unreachable, lockWarningMinutes: undefined });
    // The other tabs ask the server once it has said so here.
    if (confirmedNow) sessionEvents.announceSessionLock('locked');
  };

  const uncover = () => {
    if (!view.locked) return;
    setView({ ...view, locked: false, unlock: undefined, unreachable: false });
  };

  /** The warnings due now, from the times the page holds. Each keeps its text while shown (one announcement each). */
  const warn = () => {
    const now = serverNow();
    let lockWarningMinutes: number | undefined;
    if (!view.locked && lockAtMs !== undefined && now >= lockAtMs - lockWarningMs && now < lockAtMs) {
      if (lockWarned !== lockAtMs || view.lockWarningMinutes === undefined) {
        lockWarned = lockAtMs;
        lockWarningMinutes = Math.max(1, Math.ceil((lockAtMs - now) / 60_000));
      } else lockWarningMinutes = view.lockWarningMinutes;
    }
    let endWarning: SessionLockView['endWarning'];
    const endsAt = endsAtMs;
    if (endsAt !== undefined && endsAtUtc !== undefined && now < endsAt) {
      const due = endWarningsMs.filter((before) => now >= endsAt - before).at(-1);
      if (due !== undefined) {
        endWarning =
          endWarned === due && view.endWarning
            ? view.endWarning
            : { endsAtUtc, minutes: Math.min(due / 60_000, Math.ceil((endsAt - now) / 60_000)) };
        endWarned = due;
      }
    }
    setView({ ...view, lockWarningMinutes, endWarning });
  };

  /** One timer, to the next moment the page acts on; within a minute after a failed read. */
  const arm = () => {
    if (timer !== undefined) deps.clearTimer(timer);
    timer = undefined;
    if (!running) return;
    const now = serverNow();
    const moments: number[] = [];
    if (lockAtMs !== undefined && !view.locked) moments.push(lockAtMs - lockWarningMs, lockAtMs);
    const endsAt = endsAtMs;
    if (endsAt !== undefined) moments.push(...endWarningsMs.map((before) => endsAt - before), endsAt);
    let wait = Math.min(...moments.filter((moment) => moment > now).map((moment) => moment - now));
    // Uncovered at or past the lock time (the server said active a moment before it, as its times round to the
    // millisecond here): ask again shortly rather than leave the lock untimed until the next input or the end.
    if (lockAtMs !== undefined && !view.locked && lockAtMs <= now) wait = Math.min(wait, 1_000);
    if (failed) wait = Math.min(wait, activityIntervalMs);
    if (!Number.isFinite(wait)) return;
    timer = deps.setTimer(wake, Math.max(wait, 1_000));
  };

  /**
   * The timer: ask the server. At the lock time a read that does not answer soon (a network that drops requests rather
   * than refusing them) must not leave the page on show: after a short grace the page covers itself, and the answer,
   * when it comes, uncovers it if the session is open.
   */
  const wake = () => {
    timer = undefined;
    const atLockTime = !view.locked && lockPassed();
    void ask();
    if (atLockTime && asking && graceTimer === undefined)
      graceTimer = deps.setTimer(() => {
        graceTimer = undefined;
        if (running && asking) coverAtLockTime();
      }, lockReadGraceMs);
  };

  const answered = () => {
    if (graceTimer !== undefined) deps.clearTimer(graceTimer);
    graceTimer = undefined;
  };

  const end = () => {
    if (!running) return;
    // The cover stays until the shell gives way to sign-in (its unmounting stops the lock), so nothing of a locked page
    // shows in between.
    halt();
    deps.ended();
  };

  /**
   * Takes the server's answer: the times, and whether the session is locked. The offset is taken from when the read was
   * sent, so the page's clock errs early, never late, by the read's time on the network.
   */
  const adopt = async (status: SessionStatus, sentAt: number) => {
    failed = false;
    offsetMs = utcInstant(status.nowUtc) - sentAt;
    lockAtMs = utcInstant(status.lockAtUtc);
    endsAtMs = utcInstant(status.endsAtUtc);
    endsAtUtc = status.endsAtUtc;
    // Anything but "active" covers: the page fails closed. Uncovered only for this page's user (`sameUser`).
    if (status.state !== 'active')
      cover({ needsCode: status.unlockNeedsCode, demo: status.demo, canUnlock: status.canUnlock }, false);
    else if (view.locked) {
      let same: boolean;
      try {
        same = await deps.sameUser();
      } catch {
        // Not known (offline again): stay covered, and ask again within a minute.
        failed = true;
        arm();
        return;
      }
      if (!same || !running) return;
      uncover();
    }
    warn();
    arm();
  };

  /** One read at a time; news while one is on its way asks once more after it (it may have started too early). */
  let asking: Promise<void> | undefined;
  let askAgain = false;
  const ask = (): Promise<void> => {
    if (!running) return Promise.resolve();
    if (asking) {
      askAgain = true;
      return asking;
    }
    asking = (async () => {
      try {
        do {
          askAgain = false;
          await askOnce();
        } while (askAgain && running);
      } finally {
        asking = undefined;
      }
    })();
    return asking;
  };

  const askOnce = async () => {
    const asked = unlocks;
    const sentAt = deps.now();
    let status: SessionStatus;
    try {
      status = await deps.readStatus();
    } catch (error) {
      answered();
      if (!running || asked !== unlocks) return;
      // An ended session (401 `unauthenticated`) was reported by the client already, which shows sign-in.
      if (error instanceof ApiProblem && error.code === ProblemCodes.unauthenticated) return;
      // Offline or a server error: keep the page until its own lock time, asking again meanwhile; then cover it, and
      // past the end show sign-in.
      failed = true;
      if (endPassed()) {
        end();
        return;
      }
      if (view.locked || lockPassed() || isSessionLocked(error)) cover(view.unlock, view.unlock === undefined);
      warn();
      arm();
      return;
    }
    answered();
    // An unlock answered meanwhile is newer than this read, which may have been answered before it.
    if (!running || asked !== unlocks) return;
    await adopt(status, sentAt);
  };

  /** Covered by the page's own arithmetic: the lock time has passed. The server is asked next, and may uncover it. */
  const coverAtLockTime = () => {
    if (!view.locked && lockPassed()) cover(undefined, false);
  };

  const onInput = () => {
    if (!running || view.locked || reporting) return;
    // Past the lock time input cannot unlock: cover, and ask.
    if (lockPassed()) {
      coverAtLockTime();
      void ask();
      return;
    }
    const now = deps.now();
    if (now - lastReportedAt < activityIntervalMs) return;
    lastReportedAt = now;
    reporting = true;
    void deps
      .reportActivity()
      .then(() => {
        sessionEvents.announceSessionLock('activity');
        return ask(); // the lock moved: read the new time rather than guess it
      })
      .catch((error: unknown) => {
        if (isSessionLocked(error)) lockedByServer();
        else lastReportedAt = Number.NEGATIVE_INFINITY; // offline: the next input tries again
      })
      .finally(() => {
        reporting = false;
      });
  };

  // Shown again: covered at once when the lock time this page holds has passed, before the server is asked; the server
  // uncovers it if activity elsewhere moved the lock (the page shows again with its work intact).
  const onShown = () => {
    if (!running || document.visibilityState === 'hidden') return;
    coverAtLockTime();
    void ask();
  };

  /**
   * A request was answered `session-locked`: cover, and ask how the session unlocks. Within moments of an unlock here
   * the answer is to a request sent before it: the server is asked, and covers the page only if it is still locked
   * (no idle lock comes that soon after an unlock).
   */
  const lockedByServer = () => {
    if (!running) return;
    if (deps.now() - unlockedAt < lockReadGraceMs * 3) {
      void ask();
      return;
    }
    if (!view.locked) cover(undefined, false);
    if (view.unlock === undefined) void ask();
  };

  const unlock = async (password: string | null, code: string | null) => {
    const sentAt = deps.now();
    let status: SessionStatus;
    try {
      status = await deps.reauthenticate(password, code);
    } catch (error) {
      // What the refusal may have changed (the code now needed, the session no longer unlockable, the account locked
      // out and the session ended) is read again.
      if (error instanceof ApiProblem) void ask();
      throw error;
    }
    if (!running) return;
    unlocks++;
    unlockedAt = deps.now();
    lastReportedAt = deps.now(); // the unlock moved the lock, as activity does
    await adopt(status, sentAt);
    sessionEvents.announceSessionLock('unlocked');
  };

  const listeners: (() => void)[] = [];
  const listen = (target: EventTarget, type: string, handler: () => void, options?: AddEventListenerOptions) => {
    target.addEventListener(type, handler, options);
    listeners.push(() => target.removeEventListener(type, handler, options));
  };
  for (const type of inputEvents) listen(document, type, onInput, { capture: true, passive: true });
  listen(document, 'visibilitychange', onShown);
  listen(window, 'pageshow', onShown);
  listen(window, 'focus', onShown);
  const stopNews = sessionEvents.onSessionLockNews(() => void ask());
  const stopCover = sessionEvents.onSessionLocked(lockedByServer);

  // A cover up for another user (or nobody) does not carry over. One up for this user does: the shell was mounted again
  // (a route outside the layout and back) and the page stays covered until the server answers.
  if (view.locked && lockedFor !== sessionEvents.currentUserId) setView(openView);
  const self: Controller = {
    unlock,
    staySignedIn: () => {
      if (view.locked) return;
      lastReportedAt = Number.NEGATIVE_INFINITY;
      onInput();
    },
    check: () => void ask(),
    holds: () => running && (view.locked || lockPassed()),
  };
  controller = self;

  /** Stops listening and timing; the view stays as it is. */
  function halt() {
    running = false;
    listeners.forEach((remove) => remove());
    listeners.length = 0;
    stopNews();
    stopCover();
    if (timer !== undefined) deps.clearTimer(timer);
    timer = undefined;
    answered();
  }

  /**
   * Stops the lock: the shell is gone. The cover comes down only once nobody is signed in; a shell mounted again for the
   * same user keeps it until the server says the session is open.
   */
  function stop() {
    halt();
    if (controller === self) {
      controller = undefined;
      if (sessionEvents.currentUserId === undefined) setView(openView);
    }
  }

  void ask();
  return stop;
}
