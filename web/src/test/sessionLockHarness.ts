// A test helper, not a test: the idle lock's clock, timers and server, driven by the test (auth/sessionLock.ts), shared by
// the tests of the lock, the lock screen and the warnings.
import type { SessionLockDeps, SessionStatus } from '../auth/sessionLock';

/** A fixed server time, and a workstation whose clock is five minutes slow: the page must time from the server's. */
export const serverStart = Date.parse('2026-12-07T10:00:00Z');
export const browserSlowByMs = 5 * 60_000;
export const minute = 60_000;

export function status(
  lockAtOffsetMs: number,
  state: 'active' | 'locked' = 'active',
  serverNow = serverStart,
  more: Partial<SessionStatus> = {},
): SessionStatus {
  return {
    state,
    nowUtc: new Date(serverNow).toISOString(),
    lockAtUtc: new Date(serverStart + lockAtOffsetMs).toISOString(),
    endsAtUtc: new Date(serverStart + 12 * 60 * minute).toISOString(),
    unlockNeedsCode: false,
    demo: false,
    canUnlock: true,
    ...more,
  };
}

/** A clock, a timer queue and a server the test drives; flush() lets the promises the lock awaits settle. */
export function harness(answers: SessionStatus[]) {
  let browserNow = serverStart - browserSlowByMs;
  const timers: { callback: () => void; at: number }[] = [];
  const reads: SessionStatus[] = [...answers];
  // Once the answers run out, the last one is given again.
  const last = answers.at(-1) ?? status(30 * minute);
  const deps = {
    now: () => browserNow,
    readStatus: vi.fn(async (): Promise<SessionStatus> => reads.shift() ?? last),
    reportActivity: vi.fn(async () => {}),
    reauthenticate: vi.fn(async (): Promise<SessionStatus> => status(60 * minute)),
    ended: vi.fn(),
    sameUser: vi.fn(async () => true),
    setTimer: (callback: () => void, ms: number) => {
      const timer = { callback, at: browserNow + ms };
      timers.push(timer);
      return timer;
    },
    clearTimer: (handle: unknown) => {
      const index = timers.indexOf(handle as (typeof timers)[number]);
      if (index >= 0) timers.splice(index, 1);
    },
  } satisfies SessionLockDeps;
  return {
    deps,
    /** The server's clock now: the browser's, five minutes on. */
    serverNow: () => browserNow + browserSlowByMs,
    advance(ms: number) {
      browserNow += ms;
      for (const timer of timers.filter((t) => t.at <= browserNow)) {
        timers.splice(timers.indexOf(timer), 1);
        timer.callback();
      }
    },
    /** Time passes with no timer running (a sleeping device, a hidden tab). */
    sleep(ms: number) {
      timers.length = 0;
      browserNow += ms;
    },
    timers,
  };
}

export const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
