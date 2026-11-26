import { sessionEvents } from './sessionEvents';

describe('sessionEvents.setUser', () => {
  it('restarts the page when /me names a different user than the one it loaded for', () => {
    const onUserChanged = vi.fn();
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged });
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
