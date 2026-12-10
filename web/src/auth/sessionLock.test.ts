import { ApiProblem } from '../api/problems';
import { unsavedChanges } from '../components/useUnsavedGuard';
import { browserSlowByMs, flush, harness, minute, serverStart, status } from '../test/sessionLockHarness';
import { TestChannel } from '../test/testChannel';
import { sessionEvents } from './sessionEvents';
import {
  activityIntervalMs,
  lockReadGraceMs,
  sessionLockHolds,
  sessionLockView,
  staySignedIn,
  startSessionLock,
  unlockSession,
  type SessionLockDeps,
  type SessionStatus,
} from './sessionLock';

// Before the first connect, which opens the session channel.
vi.stubGlobal('BroadcastChannel', TestChannel);

/** What another tab of the same user says on the session channel. */
function otherTabSays(message: object) {
  const otherTab = new TestChannel('authority-records-session');
  otherTab.postMessage(message);
  TestChannel.deliverAll();
  otherTab.close();
}

/** Listens as another tab of the same user; `heard()` delivers what this tab said since, and returns it. */
function listenAsOtherTab() {
  const heard: unknown[] = [];
  const otherTab = new TestChannel('authority-records-session');
  otherTab.onmessage = (event: MessageEvent) => heard.push(event.data);
  return {
    heard() {
      TestChannel.deliverAll();
      return heard;
    },
    close: () => otherTab.close(),
  };
}

// Every lock a test starts is stopped after it, signed out, so a failed test leaves nothing listening or covered for the
// next.
const running: (() => void)[] = [];
function start(deps: Partial<SessionLockDeps>) {
  const stop = startSessionLock(deps);
  running.push(stop);
  return stop;
}
afterEach(() => {
  sessionEvents.setUser(undefined);
  running.splice(0).forEach((stop) => stop());
});

describe('the idle lock in the shell (roadmap 1.5 PR 3a and 3b)', () => {
  beforeEach(() => {
    TestChannel.queue = [];
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-a', 'agency-a');
  });

  it('times the warning and the lock from the server clock with one timer, and asks before covering', async () => {
    const h = harness([]);
    // The server: the lock is due 10 minutes after the start, but activity in another tab moves it to 20 minutes; once
    // that time has passed it answers locked.
    h.deps.readStatus.mockImplementation(async () => {
      const now = h.serverNow();
      if (now < serverStart + 9 * minute) return status(10 * minute, 'active', now);
      if (now < serverStart + 20 * minute) return status(20 * minute, 'active', now);
      return status(20 * minute, 'locked', now, { unlockNeedsCode: true });
    });
    const otherTab = listenAsOtherTab();
    const stop = start(h.deps);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(1);
    // One timer, to the warning two minutes before the lock by the server's clock: eight minutes, not the slow
    // workstation's thirteen.
    expect(h.timers).toHaveLength(1);
    expect((h.timers[0]?.at ?? 0) - (serverStart - browserSlowByMs)).toBe(8 * minute);

    // Nothing is asked while the user is idle before then.
    h.advance(8 * minute - 1);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(1);
    expect(sessionLockView().lockWarningMinutes).toBeUndefined();

    // At the warning the page asks, and the lock is still due: the warning shows.
    h.advance(1);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(sessionLockView().lockWarningMinutes).toBe(2);
    expect(h.timers).toHaveLength(1);

    // At the first lock time the page asks and is told it moved: no cover, and the warning goes.
    h.advance(2 * minute);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(3);
    expect(sessionLockView()).toMatchObject({ locked: false, lockWarningMinutes: undefined });
    expect(h.timers).toHaveLength(1);

    // At the moved time the server says locked: the cover goes up, with the code field's answer.
    h.advance(8 * minute);
    await flush();
    h.advance(2 * minute);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(5);
    expect(sessionLockView()).toMatchObject({
      locked: true,
      unlock: { needsCode: true, demo: false, canUnlock: true },
      lockWarningMinutes: undefined,
    });
    // The other tabs are told, so they ask.
    expect(otherTab.heard()).toContainEqual({ type: 'session-lock', userId: 'user-a', event: 'locked' });
    otherTab.close();
    // Signed out, the shell goes and the cover comes down.
    sessionEvents.setUser(undefined);
    stop();
    expect(sessionLockView().locked).toBe(false);
  });

  it('asks again within a second when the server says active at the lock time, rather than leave the lock untimed', async () => {
    // The server's times round to the same millisecond here: active, with the lock time no later than its now.
    const h = harness([status(0, 'active', serverStart), status(0, 'locked', serverStart + 1_000)]);
    start(h.deps);
    await flush();
    expect(sessionLockView().locked).toBe(false);
    expect(h.timers).toHaveLength(1);
    expect((h.timers[0]?.at ?? 0) - (serverStart - browserSlowByMs)).toBe(1_000);

    h.advance(1_000);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(sessionLockView().locked).toBe(true);
  });

  it('asks again within a minute when the first read fails', async () => {
    const h = harness([status(30 * minute)]);
    h.deps.readStatus.mockRejectedValueOnce(new TypeError('Failed to fetch'));
    const stop = start(h.deps);
    await flush();
    expect(h.timers).toHaveLength(1);

    h.advance(activityIntervalMs);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(sessionLockView().locked).toBe(false);
    stop();
  });

  it('covers once the lock time has passed with the server out of reach, and asks again within a minute', async () => {
    const h = harness([status(2 * minute)]);
    const stop = start(h.deps);
    await flush();
    h.deps.readStatus.mockRejectedValue(new TypeError('Failed to fetch'));

    // At the lock time the read fails: the page cannot ask, so it covers itself rather than stay on show.
    h.advance(2 * minute);
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unreachable: true, unlock: undefined });

    // Back online, the server says how it unlocks.
    h.deps.readStatus.mockResolvedValue(status(2 * minute, 'locked', serverStart + 3 * minute));
    h.advance(activityIntervalMs);
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unreachable: false, unlock: { needsCode: false } });
    stop();
  });

  it('covers at once when shown after the lock time, before the server answers, and stays covered when it says locked', async () => {
    const h = harness([status(minute)]);
    const stop = start(h.deps);
    await flush();
    let answer: (value: SessionStatus) => void = () => {};
    h.deps.readStatus.mockImplementationOnce(() => new Promise<SessionStatus>((resolve) => (answer = resolve)));

    // The device slept: no timer ran, and the lock time has passed by the server's clock.
    h.sleep(10 * minute);
    document.dispatchEvent(new Event('visibilitychange'));
    // Covered before the server answers, so nothing of the page is on show while it asks.
    expect(sessionLockView()).toMatchObject({ locked: true, unlock: undefined, unreachable: false });

    answer(status(minute, 'locked', serverStart + 10 * minute));
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unlock: { canUnlock: true } });
    stop();
  });

  it('uncovers, with its work, when the server says activity elsewhere moved the lock', async () => {
    const h = harness([status(minute)]);
    const stop = start(h.deps);
    await flush();
    h.deps.readStatus.mockResolvedValueOnce(status(20 * minute, 'active', serverStart + 10 * minute));

    h.sleep(10 * minute);
    window.dispatchEvent(new Event('focus'));
    expect(sessionLockView().locked).toBe(true);
    await flush();
    expect(sessionLockView().locked).toBe(false);
    stop();
  });

  it("re-arms when another tab announces activity, and asks on another tab's lock and unlock", async () => {
    const h = harness([status(10 * minute)]);
    const stop = start(h.deps);
    await flush();
    expect((h.timers[0]?.at ?? 0) - (serverStart - browserSlowByMs)).toBe(8 * minute);

    // Another tab of the same user was active: this one asks, and times its warning from the new lock time.
    h.deps.readStatus.mockResolvedValueOnce(status(25 * minute, 'active', serverStart + minute));
    h.advance(minute);
    otherTabSays({ type: 'session-lock', userId: 'user-a', event: 'activity' });
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(h.timers).toHaveLength(1);
    expect((h.timers[0]?.at ?? 0) - (serverStart - browserSlowByMs)).toBe(23 * minute);

    // It locked there: this one asks, and covers on the server's word.
    h.deps.readStatus.mockResolvedValueOnce(status(2 * minute, 'locked', serverStart + 2 * minute));
    otherTabSays({ type: 'session-lock', userId: 'user-a', event: 'locked' });
    await flush();
    expect(sessionLockView().locked).toBe(true);

    // Unlocked there: this one asks, and uncovers on the server's word.
    h.deps.readStatus.mockResolvedValueOnce(status(32 * minute, 'active', serverStart + 2 * minute));
    otherTabSays({ type: 'session-lock', userId: 'user-a', event: 'unlocked' });
    await flush();
    expect(sessionLockView().locked).toBe(false);
    stop();
  });

  it('asks the server when shown before the lock time, and stays uncovered', async () => {
    const h = harness([status(30 * minute)]);
    const stop = start(h.deps);
    await flush();
    window.dispatchEvent(new Event('focus'));
    expect(sessionLockView().locked).toBe(false);
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(sessionLockView().locked).toBe(false);
    stop();
  });

  it('reports input at most once a minute, and never counts its own reads', async () => {
    const h = harness([status(30 * minute)]);
    const stop = start(h.deps);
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

  it('covers on input past the lock time and asks once, however much input comes', async () => {
    const h = harness([status(minute)]);
    const stop = start(h.deps);
    await flush();
    let answer: (value: SessionStatus) => void = () => {};
    h.deps.readStatus.mockImplementationOnce(() => new Promise<SessionStatus>((resolve) => (answer = resolve)));
    h.sleep(2 * minute);

    for (let event = 0; event < 20; event++) document.dispatchEvent(new Event('pointermove'));
    await flush();
    expect(sessionLockView().locked).toBe(true);
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(h.deps.reportActivity).not.toHaveBeenCalled();

    answer(status(minute, 'locked', serverStart + 2 * minute));
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unlock: { canUnlock: true } });
    // Input on the lock screen is not activity, and asks nothing more.
    document.dispatchEvent(new KeyboardEvent('keydown'));
    await flush();
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
    expect(h.deps.reportActivity).not.toHaveBeenCalled();
    stop();
  });

  it('covers when reporting input is answered session-locked', async () => {
    const h = harness([status(30 * minute)]);
    h.deps.reportActivity.mockRejectedValueOnce(new ApiProblem(401, { status: 401, code: 'session-locked' }));
    const stop = start(h.deps);
    await flush();
    h.deps.readStatus.mockResolvedValue(status(0, 'locked'));
    document.dispatchEvent(new KeyboardEvent('keydown'));
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unlock: { canUnlock: true } });
    stop();
  });

  it('unlocks: the password and code go to the server, the page uncovers and the other tabs are told', async () => {
    const h = harness([status(0, 'locked', serverStart, { unlockNeedsCode: true })]);
    const stop = start(h.deps);
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unlock: { needsCode: true } });
    const otherTab = listenAsOtherTab();

    await unlockSession('the password', '123456');
    expect(h.deps.reauthenticate).toHaveBeenCalledWith('the password', '123456');
    expect(sessionLockView()).toMatchObject({ locked: false, unlock: undefined });
    expect(otherTab.heard()).toContainEqual({ type: 'session-lock', userId: 'user-a', event: 'unlocked' });
    otherTab.close();
    // One timer, to the new lock's warning.
    expect(h.timers).toHaveLength(1);
    stop();
  });

  it('does not cover again for a read answered before the unlock but arriving after it', async () => {
    const h = harness([status(0, 'locked')]);
    start(h.deps);
    await flush();
    let answer: (value: SessionStatus) => void = () => {};
    h.deps.readStatus.mockImplementationOnce(() => new Promise<SessionStatus>((resolve) => (answer = resolve)));
    // Shown again: a read goes out, and the user unlocks before its answer comes.
    window.dispatchEvent(new Event('focus'));
    await unlockSession('the password', null);
    expect(sessionLockView().locked).toBe(false);

    answer(status(0, 'locked'));
    await flush();
    expect(sessionLockView().locked).toBe(false);
  });

  it('keeps the cover when the shell is mounted again for the same user, until the server answers', async () => {
    const h = harness([status(0, 'locked')]);
    const stop = start(h.deps);
    await flush();
    expect(sessionLockView().locked).toBe(true);
    // The shell goes and comes back (a route outside the layout and back), the user still signed in.
    stop();
    expect(sessionLockView().locked).toBe(true);
    let answer: (value: SessionStatus) => void = () => {};
    h.deps.readStatus.mockImplementationOnce(() => new Promise<SessionStatus>((resolve) => (answer = resolve)));
    start(h.deps);
    expect(sessionLockView().locked).toBe(true);
    answer(status(30 * minute, 'active'));
    await flush();
    expect(sessionLockView().locked).toBe(false);
  });

  it('covers by its own arithmetic when the read at the lock time does not answer', async () => {
    const h = harness([status(2 * minute)]);
    start(h.deps);
    await flush();
    // A network that drops requests: the read never settles.
    h.deps.readStatus.mockImplementation(() => new Promise<SessionStatus>(() => {}));
    h.advance(2 * minute);
    await flush();
    expect(sessionLockView().locked).toBe(false);
    h.advance(lockReadGraceMs);
    expect(sessionLockView()).toMatchObject({ locked: true, unlock: undefined });
  });

  it('covers at the longest lock any agency may have when the server was never reached', async () => {
    const h = harness([]);
    h.deps.readStatus.mockRejectedValue(new TypeError('Failed to fetch'));
    start(h.deps);
    await flush();
    for (let step = 0; step < 29; step++) {
      h.advance(minute);
      await flush();
    }
    expect(sessionLockView().locked).toBe(false);
    h.advance(minute);
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unreachable: true });
  });

  it('asks rather than covers for a session-locked answer just after an unlock', async () => {
    const h = harness([status(0, 'locked')]);
    start(h.deps);
    await flush();
    await unlockSession('the password', null);
    expect(sessionLockView().locked).toBe(false);
    h.deps.readStatus.mockResolvedValue(status(60 * minute, 'active'));
    // A request sent before the unlock, answered after it.
    sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/incidents');
    expect(sessionLockView().locked).toBe(false);
    await flush();
    expect(sessionLockView().locked).toBe(false);
    expect(h.deps.readStatus).toHaveBeenCalledTimes(2);
  });

  it("does not uncover when the open session is now someone else's, and stays covered while that cannot be told", async () => {
    const h = harness([status(0, 'locked')]);
    start(h.deps);
    await flush();
    // Someone else signed in on this browser meanwhile: the server's "active" is their session.
    h.deps.readStatus.mockResolvedValue(status(30 * minute, 'active'));
    h.deps.sameUser.mockResolvedValueOnce(false);
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(sessionLockView().locked).toBe(true);

    h.deps.sameUser.mockRejectedValueOnce(new TypeError('Failed to fetch'));
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(sessionLockView().locked).toBe(true);
    expect(h.timers).toHaveLength(1);

    // The same user after all: uncovered.
    h.advance(activityIntervalMs);
    await flush();
    expect(sessionLockView().locked).toBe(false);
    expect(h.deps.sameUser).toHaveBeenCalledTimes(3);
  });

  it('says the page holds its work under the lock when covered, or once its lock time has passed', async () => {
    const h = harness([status(2 * minute)]);
    start(h.deps);
    await flush();
    expect(sessionLockHolds()).toBe(false);
    // Away (the back-forward cache, a sleeping device) past the lock time: not yet covered, but it holds.
    h.sleep(3 * minute);
    expect(sessionLockView().locked).toBe(false);
    expect(sessionLockHolds()).toBe(true);
  });

  it('covers for any state but active (it fails closed)', async () => {
    const h = harness([{ ...status(30 * minute), state: 'unknown' }]);
    start(h.deps);
    await flush();
    expect(sessionLockView().locked).toBe(true);
  });

  it('keeps the cover when the unlock is refused, and asks again what it needs', async () => {
    const h = harness([status(0, 'locked')]);
    const stop = start(h.deps);
    await flush();
    // Thirty minutes passed meanwhile: the server wants the code now.
    h.deps.reauthenticate.mockRejectedValueOnce(
      new ApiProblem(400, { status: 400, code: 'validation', errors: { Code: ['Enter the code.'] } }),
    );
    h.deps.readStatus.mockResolvedValue(status(0, 'locked', serverStart + 30 * minute, { unlockNeedsCode: true }));

    await expect(unlockSession('the password', null)).rejects.toMatchObject({ code: 'validation' });
    await flush();
    expect(sessionLockView()).toMatchObject({ locked: true, unlock: { needsCode: true } });
    stop();
  });

  it('warns 15 and 5 minutes before the end, each once, and shows sign-in at the end when the server cannot say', async () => {
    const end = 12 * 60 * minute;
    // The idle lock is not due before the end here (each read moves it, as the user's activity would).
    const h = harness([]);
    h.deps.readStatus.mockImplementation(async () =>
      status(h.serverNow() - serverStart + 30 * minute, 'active', h.serverNow()),
    );
    const stop = start(h.deps);
    await flush();

    h.sleep(end - 15 * minute - minute);
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(sessionLockView().endWarning).toBeUndefined();

    h.sleep(minute);
    window.dispatchEvent(new Event('focus'));
    await flush();
    const fifteen = sessionLockView().endWarning;
    expect(fifteen).toEqual({ endsAtUtc: new Date(serverStart + end).toISOString(), minutes: 15 });

    // The same warning stays as it was (its text announced once), however often the page asks meanwhile.
    h.sleep(5 * minute);
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(sessionLockView().endWarning).toBe(fifteen);

    h.sleep(5 * minute);
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(sessionLockView().endWarning).toMatchObject({ minutes: 5 });

    // At the end the server cannot be reached: the page shows sign-in all the same.
    h.deps.readStatus.mockRejectedValue(new TypeError('Failed to fetch'));
    h.sleep(5 * minute);
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(h.deps.ended).toHaveBeenCalledTimes(1);
    stop();
  });

  it('"Stay signed in" reports the activity at once, and the warning goes', async () => {
    const h = harness([status(10 * minute)]);
    const stop = start(h.deps);
    await flush();
    // Input a moment ago: within the minute, so it would not be reported again by itself.
    document.dispatchEvent(new KeyboardEvent('keydown'));
    await flush();
    expect(h.deps.reportActivity).toHaveBeenCalledTimes(1);

    h.deps.readStatus.mockResolvedValueOnce(status(10 * minute, 'active', serverStart + 8 * minute));
    h.advance(8 * minute);
    await flush();
    expect(sessionLockView().lockWarningMinutes).toBe(2);

    h.deps.readStatus.mockResolvedValue(status(38 * minute, 'active', serverStart + 8 * minute));
    staySignedIn();
    await flush();
    expect(h.deps.reportActivity).toHaveBeenCalledTimes(2);
    expect(sessionLockView().lockWarningMinutes).toBeUndefined();
    stop();
  });

  it('stops listening once stopped', async () => {
    const h = harness([status(30 * minute)]);
    const stop = start(h.deps);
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
  it('covers the page where the lock screen runs, keeping the user and leaving nothing', async () => {
    const onSignedOut = vi.fn();
    const assign = vi.fn();
    vi.stubGlobal('location', { ...window.location, assign, origin: window.location.origin });
    try {
      sessionEvents.connect({ onSignedOut, onUserChanged: () => {}, onAgencyChanged: () => {} });
      sessionEvents.setUser(undefined);
      sessionEvents.setUser('user-a', 'agency-a');
      const h = harness([status(30 * minute)]);
      const stop = start(h.deps);
      await flush();
      h.deps.readStatus.mockResolvedValue(status(0, 'locked'));

      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/incidents');
      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/auth/me');
      expect(sessionLockView().locked).toBe(true);
      await flush();

      expect(sessionLockView()).toMatchObject({ locked: true, unlock: { canUnlock: true } });
      expect(onSignedOut).not.toHaveBeenCalled();
      expect(sessionEvents.currentUserId).toBe('user-a');
      expect(assign).not.toHaveBeenCalled();
      expect(document.documentElement.style.visibility).toBe('');
      stop();
    } finally {
      vi.unstubAllGlobals();
      vi.stubGlobal('BroadcastChannel', TestChannel);
    }
  });

  it('goes to the unlock page with the way back where no lock screen runs', () => {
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
