import { ApiProblem } from '../api/problems';
import { TestChannel } from '../test/testChannel';
import { sessionEvents } from './sessionEvents';

// Before the first connect, which opens the session channel: messages between tabs arrive when a test says so.
vi.stubGlobal('BroadcastChannel', TestChannel);

describe('sessionEvents.setUser', () => {
  it('restarts the page when /me names a different user than the one it loaded for', () => {
    const onUserChanged = vi.fn();
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged, onAgencyChanged: () => {} });
    sessionEvents.setUser(undefined);
    expect(sessionEvents.setUser('user-a')).toBe(true);
    expect(sessionEvents.setUser('user-a')).toBe(true);
    expect(onUserChanged).not.toHaveBeenCalled();

    expect(sessionEvents.setUser('user-b')).toBe(false);
    expect(onUserChanged).toHaveBeenCalledTimes(1);
    // The guard keeps comparing with the original user until the page restarts.
    expect(sessionEvents.currentUserId).toBe('user-a');
  });
});

describe('a page that signed in as another user and is loading afresh (a demo visitor changing role)', () => {
  it('is not disturbed by what the last user’s requests are answered, until it starts again', () => {
    const handlers = { onSignedOut: vi.fn(), onUserChanged: vi.fn(), onAgencyChanged: vi.fn() };
    sessionEvents.connect(handlers);
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-a');

    sessionEvents.announceChangedUser('user-b');
    sessionEvents.reportProblem(new ApiProblem(401, { status: 401 }), '/api/v1/incidents');
    expect(sessionEvents.setUser('user-b')).toBe(false);
    expect(handlers.onSignedOut).not.toHaveBeenCalled();
    expect(handlers.onUserChanged).not.toHaveBeenCalled();
    // It still states the user it loaded for.
    expect(sessionEvents.currentUserId).toBe('user-a');

    // Brought back by the browser instead of loaded: it finds another user, and starts afresh.
    sessionEvents.pageRestored();
    expect(sessionEvents.setUser('user-b')).toBe(false);
    expect(handlers.onUserChanged).toHaveBeenCalledTimes(1);
    sessionEvents.setUser(undefined);
  });

  it('tells the other tabs that another user is signed in', () => {
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
    TestChannel.queue = [];
    const other = new TestChannel('authority-records-session');
    const heard: unknown[] = [];
    other.onmessage = (event) => heard.push(event.data);
    sessionEvents.announceChangedUser('user-b');
    TestChannel.deliverAll();
    other.close();
    expect(heard).toEqual([{ type: 'signed-in', userId: 'user-b' }]);
  });
});

describe('the agency the page loaded for (classic B0, D17)', () => {
  it('restarts the page when /me names another agency for the same user, and keeps stating the first', () => {
    const onUserChanged = vi.fn();
    const onAgencyChanged = vi.fn();
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged, onAgencyChanged });
    sessionEvents.setUser(undefined);
    expect(sessionEvents.currentAgencyId).toBeUndefined();

    expect(sessionEvents.setUser('user-a', 'agency-a')).toBe(true);
    expect(sessionEvents.setUser('user-a', 'agency-a')).toBe(true);
    // An answer that says nothing of the agency (a sign-in step) changes nothing.
    expect(sessionEvents.setUser('user-a')).toBe(true);
    expect(onAgencyChanged).not.toHaveBeenCalled();

    expect(sessionEvents.setUser('user-a', 'agency-b')).toBe(false);
    expect(onAgencyChanged).toHaveBeenCalledTimes(1);
    expect(onUserChanged).not.toHaveBeenCalled();
    // Every request still states the agency the page loaded for until the page restarts.
    expect(sessionEvents.currentAgencyId).toBe('agency-a');
  });

  it('restarts the page on a 409 agency-changed, and on no other 409', () => {
    const onAgencyChanged = vi.fn();
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged });
    sessionEvents.reportProblem(new ApiProblem(409, { status: 409, code: 'concurrency' }), '/api/v1/incidents/a');
    expect(onAgencyChanged).not.toHaveBeenCalled();
    sessionEvents.reportProblem(new ApiProblem(409, { status: 409, code: 'agency-changed' }), '/api/v1/incidents/a');
    expect(onAgencyChanged).toHaveBeenCalledTimes(1);
  });

  it('is forgotten with the user, so the next sign-in states its own', () => {
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
    sessionEvents.setUser('user-a', 'agency-a');
    sessionEvents.setUser(undefined);
    expect(sessionEvents.currentAgencyId).toBeUndefined();
    sessionEvents.announceSignedIn('user-a', 'agency-b');
    expect(sessionEvents.currentAgencyId).toBe('agency-b');
    sessionEvents.setUser(undefined);
  });
});

describe('the agency-changed message (classic B0, D16, D17)', () => {
  const channelName = 'authority-records-session';

  function connected() {
    const handlers = {
      onSignedOut: vi.fn(),
      onUserChanged: vi.fn(),
      onAgencyChanged: vi.fn(),
      onAgencyRestored: vi.fn(),
    };
    sessionEvents.connect(handlers);
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-a', 'agency-a');
    TestChannel.queue = [];
    return handlers;
  }

  it("tells the other tabs where this tab moved the session, and keeps stating the page's own agency", () => {
    connected();
    const other = new TestChannel(channelName);
    const heard: unknown[] = [];
    other.onmessage = (event) => heard.push(event.data);

    sessionEvents.announceAgencyChanged('agency-b');
    TestChannel.deliverAll();

    expect(heard).toEqual([{ type: 'agency-changed', userId: 'user-a', agencyId: 'agency-b' }]);
    expect(sessionEvents.currentAgencyId).toBe('agency-a');
    other.close();
  });

  it("hears another tab's switch as a change, and a switch back to the page's agency as a return", () => {
    const handlers = connected();
    const other = new TestChannel(channelName);

    other.postMessage({ type: 'agency-changed', userId: 'user-a', agencyId: 'agency-b' });
    TestChannel.deliverAll();
    expect(handlers.onAgencyChanged).toHaveBeenCalledWith('agency-b');
    expect(handlers.onAgencyRestored).not.toHaveBeenCalled();

    other.postMessage({ type: 'agency-changed', userId: 'user-a', agencyId: 'agency-a' });
    TestChannel.deliverAll();
    expect(handlers.onAgencyRestored).toHaveBeenCalledTimes(1);
    expect(handlers.onAgencyChanged).toHaveBeenCalledTimes(1);
    expect(handlers.onUserChanged).not.toHaveBeenCalled();
    other.close();
  });

  it('treats a switch by another user as a change of user, never of agency', () => {
    const handlers = connected();
    const other = new TestChannel(channelName);
    other.postMessage({ type: 'agency-changed', userId: 'user-b', agencyId: 'agency-a' });
    TestChannel.deliverAll();
    expect(handlers.onUserChanged).toHaveBeenCalledTimes(1);
    expect(handlers.onAgencyChanged).not.toHaveBeenCalled();
    expect(handlers.onAgencyRestored).not.toHaveBeenCalled();
    other.close();
  });

  it('says nothing while nobody is signed in, and names the agency /auth/me reports', () => {
    const handlers = connected();
    const other = new TestChannel(channelName);
    const heard: unknown[] = [];
    other.onmessage = (event) => heard.push(event.data);
    sessionEvents.setUser(undefined);
    sessionEvents.announceAgencyChanged('agency-b');
    TestChannel.deliverAll();
    expect(heard).toEqual([]);

    sessionEvents.setUser('user-a', 'agency-a');
    expect(sessionEvents.setUser('user-a', 'agency-b')).toBe(false);
    expect(handlers.onAgencyChanged).toHaveBeenCalledWith('agency-b');
    other.close();
    sessionEvents.setUser(undefined);
  });
});

describe('a session that must set a new password (roadmap 1.5, D14)', () => {
  it('goes to the set-password page with this page as its return address, and a sign-in refusal stays the form’s', () => {
    const assign = vi.fn();
    vi.stubGlobal('location', {
      ...window.location,
      assign,
      origin: window.location.origin,
      pathname: '/app/incidents',
      search: '?q=1',
      hash: '',
    });
    try {
      sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
      const refusal = new ApiProblem(403, { status: 403, code: 'password-change-required' });

      sessionEvents.reportProblem(refusal, '/api/v1/auth/sign-in');
      expect(assign).not.toHaveBeenCalled();

      sessionEvents.reportProblem(refusal, '/api/v1/incidents/search');
      expect(assign).toHaveBeenCalledTimes(1);
      expect(assign).toHaveBeenCalledWith(
        `/account/set-password?returnUrl=${encodeURIComponent('/app/incidents?q=1')}`,
      );

      // Whoever stays, to copy what they were typing, is not asked again at every request; the page shown again does ask.
      sessionEvents.reportProblem(refusal, '/api/v1/incidents/search');
      expect(assign).toHaveBeenCalledTimes(1);
      sessionEvents.pageRestored();
      sessionEvents.reportProblem(refusal, '/api/v1/incidents/search');
      expect(assign).toHaveBeenCalledTimes(2);
    } finally {
      vi.unstubAllGlobals();
      vi.stubGlobal('BroadcastChannel', TestChannel);
    }
  });
});
