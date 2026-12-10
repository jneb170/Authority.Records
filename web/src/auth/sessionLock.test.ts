import { ApiProblem } from '../api/problems';
import { unsavedChanges } from '../components/useUnsavedGuard';
import { TestChannel } from '../test/testChannel';
import { sessionEvents } from './sessionEvents';
import { activityIntervalMs, startSessionLock, type SessionLockDeps, type SessionStatus } from './sessionLock';

// Before the first connect, which opens the session channel.
vi.stubGlobal('BroadcastChannel', TestChannel);

/** A fixed server time, and a workstation whose clock is five minutes slow: the page must time from the server's. */
const serverStart = Date.parse('2026-12-07T10:00:00Z');
const browserSlowByMs = 5 * 60_000;

function status(lockAtOffsetMs: number, state: 'active' | 'locked' = 'active', serverNow = serverStart): SessionStatus {
  return {
    state,
    nowUtc: new Date(serverNow).toISOString(),
    lockAtUtc: new Date(serverStart + lockAtOffsetMs).toISOString(),
    endsAtUtc: new Date(serverStart + 12 * 3_600_000).toISOString(),
    unlockNeedsCode: false,
    demo: false,
    canUnlock: true,
  };
}

/** A clock, a timer queue and a server the test drives; flush() lets the promises the lock awaits settle. */
function harness(answers: SessionStatus[]) {
  let browserNow = serverStart - browserSlowByMs;
  const timers: { callback: () => void; at: number }[] = [];
  const reads: SessionStatus[] = [...answers];
  // Once the answers run out, the last one is given again.
  const last = answers.at(-1) ?? status(30 * 60_000);
  const deps = {
    now: () => browserNow,
    readStatus: vi.fn(async (): Promise<SessionStatus> => reads.shift() ?? last),
    reportActivity: vi.fn(async () => {}),
    locked: vi.fn(),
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
    advance(ms: number) {
      browserNow += ms;
      for (const timer of timers.filter((t) => t.at <= browserNow)) {
        timers.splice(timers.indexOf(timer), 1);
        timer.callback();
      }
    },
    timers,
  };
}

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('the idle lock in the shell (roadmap 1.5 PR 3a)', () => {
  beforeEach(() => {
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-a', 'agency-a');
  });

  it('times the lock from the server clock with one timer, and asks again before leaving', async () => {
    const h = harness([]);
    // The server: the lock is due 10 minutes after the start, but activity in another tab moves it to 20 minutes; once
    // that time has passed it answers locked.
    const serverNow = () => h.deps.now() + browserSlowByMs;
    h.deps.readStatus.mockImplementation(async () => {
      const now = serverNow();
      if (now < serverStart + 5 * 60_000) return status(10 * 60_000, 'active', now);
      if (now < serverStart + 20 * 60_000) return status(20 * 60_000, 'active', now);
      return status(20 * 60_000, 'locked', now);
    });
    const stop = startSessionLock(h.deps);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(1);
    // One timer, to the lock time by the server's clock: ten minutes, not the slow workstation's fifteen.
    expect(h.timers).toHaveLength(1);
    expect((h.timers[0]?.at ?? 0) - (serverStart - browserSlowByMs)).toBe(10 * 60_000);

    // Nothing is asked while the user is idle before the lock time.
    h.advance(10 * 60_000 - 1);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(1);

    // At the first lock time the page asks and is told it moved: it stays, with one timer to the new time.
    h.advance(1);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(h.deps.locked).not.toHaveBeenCalled();
    expect(h.timers).toHaveLength(1);

    // At the moved time the server says locked: the page leaves.
    h.advance(10 * 60_000);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(3);
    expect(h.deps.locked).toHaveBeenCalledTimes(1);
    stop();
  });

  it('asks again within a minute when the first read fails', async () => {
    const h = harness([status(30 * 60_000)]);
    h.deps.readStatus.mockRejectedValueOnce(new TypeError('Failed to fetch'));
    const stop = startSessionLock(h.deps);
    await flush();
    expect(h.timers).toHaveLength(1);

    h.advance(activityIntervalMs);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(h.deps.locked).not.toHaveBeenCalled();
    stop();
  });

  it('leaves once the lock time has passed with the server out of reach', async () => {
    const h = harness([status(2 * 60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    h.deps.readStatus.mockRejectedValue(new TypeError('Failed to fetch'));

    // At the lock time the read fails: the page cannot ask, so it leaves rather than stay on show.
    h.advance(2 * 60_000);
    await flush();
    expect(h.deps.locked).toHaveBeenCalledTimes(1);
    stop();
  });

  it('hides at once when shown after the lock time, and leaves when the server says locked', async () => {
    const h = harness([status(60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    let answer: (value: SessionStatus) => void = () => {};
    h.deps.readStatus.mockImplementationOnce(() => new Promise<SessionStatus>((resolve) => (answer = resolve)));

    // The device slept: no timer ran, and the lock time has passed by the server's clock.
    h.timers.length = 0;
    h.advance(10 * 60_000);
    document.dispatchEvent(new Event('visibilitychange'));
    // Hidden before the server answers, so nothing of the page is on show while it asks.
    expect(document.documentElement.style.visibility).toBe('hidden');
    expect(h.deps.locked).not.toHaveBeenCalled();

    answer(status(60_000, 'locked', serverStart + 10 * 60_000));
    await flush();
    expect(h.deps.locked).toHaveBeenCalledTimes(1);
    document.documentElement.style.visibility = '';
    stop();
  });

  it('shows again, with its work, when the server says activity elsewhere moved the lock', async () => {
    const h = harness([status(60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    h.deps.readStatus.mockResolvedValueOnce(status(20 * 60_000, 'active', serverStart + 10 * 60_000));

    h.timers.length = 0;
    h.advance(10 * 60_000);
    window.dispatchEvent(new Event('focus'));
    expect(document.documentElement.style.visibility).toBe('hidden');
    await flush();

    expect(document.documentElement.style.visibility).toBe('');
    expect(h.deps.locked).not.toHaveBeenCalled();
    stop();
  });

  it('asks the server when another tab announces the lock or activity', async () => {
    const h = harness([status(30 * 60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    // Another tab of the same user, on the session channel.
    const otherTab = new TestChannel('authority-records-session');
    otherTab.postMessage({ type: 'session-lock', userId: 'user-a', event: 'activity' });
    TestChannel.deliverAll();
    otherTab.close();
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    stop();
  });

  it('asks the server when shown before the lock time, and stays', async () => {
    const h = harness([status(30 * 60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(h.deps.locked).not.toHaveBeenCalled();
    stop();
  });

  it('reports input at most once a minute, and never counts its own reads', async () => {
    const h = harness([status(30 * 60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    document.dispatchEvent(new KeyboardEvent('keydown'));
    await flush();
    document.dispatchEvent(new KeyboardEvent('keydown'));
    document.dispatchEvent(new Event('pointerdown'));
    await flush();
    expect(h.deps.reportActivity).toHaveBeenCalledTimes(1);

    h.advance(61_000);
    await flush();
    document.dispatchEvent(new Event('wheel'));
    await flush();
    expect(h.deps.reportActivity).toHaveBeenCalledTimes(2);
    stop();
  });

  it('asks once at a time when input keeps coming past the lock time', async () => {
    const h = harness([status(60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    let answer: (value: SessionStatus) => void = () => {};
    h.deps.readStatus.mockImplementationOnce(() => new Promise<SessionStatus>((resolve) => (answer = resolve)));
    h.timers.length = 0;
    h.advance(2 * 60_000);

    for (let event = 0; event < 20; event++) document.dispatchEvent(new Event('pointermove'));
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);

    answer(status(60_000, 'locked', serverStart + 2 * 60_000));
    await flush();
    expect(h.deps.locked).toHaveBeenCalledTimes(1);
    stop();
  });

  it('leaves when reporting input is answered session-locked', async () => {
    const h = harness([status(30 * 60_000)]);
    h.deps.reportActivity.mockRejectedValueOnce(new ApiProblem(401, { status: 401, code: 'session-locked' }));
    const stop = startSessionLock(h.deps);
    await flush();
    document.dispatchEvent(new KeyboardEvent('keydown'));
    await flush();
    expect(h.deps.locked).toHaveBeenCalledTimes(1);
    stop();
  });

  it('stops listening once stopped', async () => {
    const h = harness([status(30 * 60_000)]);
    const stop = startSessionLock(h.deps);
    await flush();
    stop();
    document.dispatchEvent(new KeyboardEvent('keydown'));
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(h.deps.reportActivity).not.toHaveBeenCalled();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(1);
    expect(h.timers).toHaveLength(0);
  });
});

describe('session-locked is never treated as signed out', () => {
  it('goes to the unlock page with the way back, keeping the user', () => {
    const onSignedOut = vi.fn();
    const assign = vi.fn();
    vi.stubGlobal('location', {
      ...window.location,
      assign,
      origin: window.location.origin,
      pathname: '/app/incidents',
      search: '?q=1',
      hash: '',
    });
    const leaveWithoutAsking = vi.spyOn(unsavedChanges, 'leaveWithoutAsking');
    try {
      sessionEvents.connect({ onSignedOut, onUserChanged: () => {}, onAgencyChanged: () => {} });
      sessionEvents.setUser(undefined);
      sessionEvents.setUser('user-a', 'agency-a');
      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/incidents');
      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/auth/me');

      expect(onSignedOut).not.toHaveBeenCalled();
      expect(sessionEvents.currentUserId).toBe('user-a');
      // Nothing of the page stays on show, and no "Leave site?" for unsaved input holds it there.
      expect(document.documentElement.style.visibility).toBe('hidden');
      expect(leaveWithoutAsking).toHaveBeenCalledTimes(1);
      expect(assign).toHaveBeenCalledTimes(1);
      expect(assign).toHaveBeenCalledWith(`/account/unlock?returnUrl=${encodeURIComponent('/app/incidents?q=1')}`);
    } finally {
      leaveWithoutAsking.mockRestore();
      unsavedChanges.resumeAsking();
      document.documentElement.style.visibility = '';
      vi.unstubAllGlobals();
      vi.stubGlobal('BroadcastChannel', TestChannel);
    }
  });

  it('signs out on unauthenticated, as before', () => {
    const onSignedOut = vi.fn();
    sessionEvents.connect({ onSignedOut, onUserChanged: () => {}, onAgencyChanged: () => {} });
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-a', 'agency-a');
    sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'unauthenticated' }), '/api/v1/incidents');
    expect(onSignedOut).toHaveBeenCalledWith('expired');
  });
});
