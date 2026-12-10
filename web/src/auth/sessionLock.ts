// The idle lock in the React shell, PR 3a's interim client (roadmap 1.5, D4, D5): the user's input is reported to the
// server at most once a minute, and the page leaves for /account/unlock once the session has locked, coming back after
// the unlock. PR 3b replaces the leaving with the lock screen over the page.
//
// The server decides; the page follows. Its lock time comes from GET /api/v1/auth/session, timed from the server's
// clock (the offset to nowUtc), never the workstation's: a clock five minutes slow would lock five minutes late. One timer
// fires at the lock time and asks the server before leaving (activity in another tab may have moved it); nothing polls
// while the user is idle. A read that fails is asked again within a minute, and once the lock time has passed with the
// server out of reach the page leaves. When the page is shown again (visibilitychange, pageshow, focus) it decides first
// by itself, hiding at once when the lock time has passed (a hidden tab's timers slow, a sleeping device's stop, and a
// page from the back-forward cache runs none), and then asks the server, which decides whether it leaves. A lock or activity announced by another tab
// is a reason to ask, never the answer. Never counted as activity: the status read, a timer, a refetch.
import { api, unwrap } from '../api/client';
import { ApiProblem, ProblemCodes } from '../api/problems';
import type { components } from '../api/schema.gen';
import { sessionEvents } from './sessionEvents';

export type SessionStatus = components['schemas']['SessionStatusResponse'];

/** How often input is reported at most, and how long a failed read waits before it is asked again. */
export const activityIntervalMs = 60_000;

const inputEvents = ['keydown', 'pointerdown', 'pointermove', 'wheel', 'touchstart'] as const;

/** What the lock depends on, replaceable in tests. */
export interface SessionLockDeps {
  now: () => number;
  readStatus: () => Promise<SessionStatus>;
  reportActivity: () => Promise<void>;
  locked: () => void;
  setTimer: (callback: () => void, ms: number) => unknown;
  clearTimer: (handle: unknown) => void;
}

const defaultDeps: SessionLockDeps = {
  now: () => Date.now(),
  readStatus: () => unwrap(() => api.GET('/api/v1/auth/session')),
  reportActivity: async () => {
    await unwrap(() => api.POST('/api/v1/auth/session/activity'));
  },
  locked: () => sessionEvents.sessionLocked(),
  setTimer: (callback, ms) => window.setTimeout(callback, ms),
  clearTimer: (handle) => window.clearTimeout(handle as number),
};

/** Starts the lock for the signed-in user. Returns the way to stop it (the shell unmounting, a sign-out). */
export function startSessionLock(overrides: Partial<SessionLockDeps> = {}): () => void {
  const deps = { ...defaultDeps, ...overrides };
  let running = true;
  let offsetMs = 0; // server time minus this browser's
  let lockAtMs: number | undefined; // in server time
  let timer: unknown;
  let lastReportedAt = Number.NEGATIVE_INFINITY;
  let reporting = false;

  const serverNow = () => deps.now() + offsetMs;
  const passed = () => lockAtMs !== undefined && serverNow() >= lockAtMs;

  const leave = () => {
    if (!running) return;
    stop();
    deps.locked();
  };

  /** One timer: to the lock time, or after a failed read within a minute (never later than the lock time). */
  const arm = (afterFailure = false) => {
    if (timer !== undefined) deps.clearTimer(timer);
    timer = undefined;
    if (!running) return;
    const untilLock = lockAtMs === undefined ? Number.POSITIVE_INFINITY : Math.max(lockAtMs - serverNow(), 1_000);
    const wait = afterFailure ? Math.min(untilLock, activityIntervalMs) : untilLock;
    if (wait === Number.POSITIVE_INFINITY) return;
    timer = deps.setTimer(() => void ask(), wait);
  };

  let asking = false;

  /** Asks the server, one read at a time (input past the lock time fires many events). */
  const ask = async () => {
    if (!running || asking) return;
    asking = true;
    try {
      await askOnce();
    } finally {
      asking = false;
    }
  };

  /** A locked answer leaves; any problem the client reports is handled there (sessionEvents). */
  const askOnce = async () => {
    let status: SessionStatus;
    try {
      status = await deps.readStatus();
    } catch (error) {
      // `session-locked` and `unauthenticated` were reported by the client already. Offline or a server error: keep the
      // page until its own lock time, asking again meanwhile, and leave once that time has passed.
      if (error instanceof ApiProblem && error.code === ProblemCodes.sessionLocked) leave();
      else if (passed()) leave();
      else arm(true);
      return;
    }
    offsetMs = Date.parse(status.nowUtc) - deps.now();
    lockAtMs = Date.parse(status.lockAtUtc);
    if (status.state === 'locked') {
      leave();
      return;
    }
    if (hiddenForLock) {
      hiddenForLock = false;
      document.documentElement.style.visibility = '';
    }
    arm();
  };

  const onInput = () => {
    if (!running || reporting) return;
    // Past the lock time input cannot unlock: ask, and leave if the server agrees.
    if (passed()) {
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
        if (error instanceof ApiProblem && error.code === ProblemCodes.sessionLocked) leave();
        else lastReportedAt = Number.NEGATIVE_INFINITY; // offline: the next input tries again
      })
      .finally(() => {
        reporting = false;
      });
  };

  // Shown again past the lock time this page holds: hidden at once, before the server is asked, and left only if the server
  // says locked or cannot be reached; activity in another tab may have moved the lock, and then the page shows again with
  // its work intact.
  let hiddenForLock = false;
  const onShown = () => {
    if (!running || document.visibilityState === 'hidden') return;
    if (passed()) {
      hiddenForLock = true;
      document.documentElement.style.visibility = 'hidden';
    }
    void ask();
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

  function stop() {
    running = false;
    listeners.forEach((remove) => remove());
    listeners.length = 0;
    stopNews();
    if (timer !== undefined) deps.clearTimer(timer);
    timer = undefined;
  }

  void ask();
  return stop;
}
