import { ApiProblem } from '../api/problems';
import { sessionEvents } from './sessionEvents';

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
