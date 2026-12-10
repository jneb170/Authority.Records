import { act, renderHook } from '@testing-library/react';
import { ApiProblem } from '../api/problems';
import { sessionEvents } from '../auth/sessionEvents';
import { lockEvents } from './lockEvents';
import { useRecordLock, type LockRoutes } from './useRecordLock';
import { TestChannel } from '../test/testChannel';

function routes(): LockRoutes & { calls: string[] } {
  const calls: string[] = [];
  return {
    calls,
    acquire: vi.fn(async () => void calls.push('acquire')),
    renew: vi.fn(async () => void calls.push('renew')),
    release: vi.fn(async () => void calls.push('release')),
    releaseUrl: '/api/v1/things/1/lock',
  };
}

describe('useRecordLock', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    TestChannel.open.clear();
    TestChannel.queue = [];
    vi.stubGlobal('BroadcastChannel', TestChannel);
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response(null, { status: 204 })),
    );
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('renews on input at most once a third of the timeout, never on a timer alone', async () => {
    const r = routes();
    const { result } = renderHook(() => useRecordLock('thing:1', 600, r));
    await act(() => result.current.startEditing());
    expect(result.current.mode).toBe('editing');

    act(() => result.current.noteActivity());
    expect(r.renew).not.toHaveBeenCalled();

    await act(async () => vi.advanceTimersByTime(199_000));
    expect(r.renew).not.toHaveBeenCalled(); // time alone renews nothing
    act(() => result.current.noteActivity());
    expect(r.renew).not.toHaveBeenCalled();

    await act(async () => vi.advanceTimersByTime(1_000));
    await act(async () => result.current.noteActivity());
    expect(r.renew).toHaveBeenCalledTimes(1);
  });

  it('warns in the last minute and leaves edit mode when the lock lapses', async () => {
    const r = routes();
    const { result } = renderHook(() => useRecordLock('thing:1', 120, r));
    await act(() => result.current.startEditing());
    await act(async () => vi.advanceTimersByTime(59_000));
    expect(result.current.expiring).toBe(false);
    await act(async () => vi.advanceTimersByTime(2_000));
    expect(result.current.expiring).toBe(true);
    await act(async () => vi.advanceTimersByTime(60_000));
    expect(result.current.mode).toBe('lapsed');
  });

  it('keeps the refusal and stays in view mode when the lock cannot be taken', async () => {
    const r = routes();
    r.acquire = vi.fn(async () => {
      throw new (await import('../api/problems')).ApiProblem(409, {
        code: 'record.lock.held',
        lockedBy: { userId: 'u2', displayName: 'D. Reyes' },
      });
    });
    const { result } = renderHook(() => useRecordLock('thing:1', 600, r));
    await act(async () => void (await result.current.startEditing()));
    expect(result.current.mode).toBe('view');
    expect(result.current.problem?.problem.lockedBy?.displayName).toBe('D. Reyes');
  });

  it('takes the lock another way where the record needs it, and edits as after a plain acquire (1.1 PR 3)', async () => {
    const r = routes();
    const amend = vi.fn(async () => void r.calls.push('amend'));
    const { result } = renderHook(() => useRecordLock('thing:1', 600, r));

    let editing = false;
    await act(async () => void (editing = await result.current.startEditing(amend)));

    expect(editing).toBe(true);
    expect(result.current.mode).toBe('editing');
    expect(r.calls).toEqual(['amend']);
    // A refused override is kept as the refusal, as a refused acquire is.
    const refused = vi.fn(async () => {
      throw new ApiProblem(422, { code: 'incident.amendment.not-approved' });
    });
    await act(async () => void (await result.current.stopEditing()));
    await act(async () => void (await result.current.startEditing(refused)));
    expect(result.current.mode).toBe('view');
    expect(result.current.problem?.code).toBe('incident.amendment.not-approved');
    // A refused reason, or no answer, is the caller's to show, not the banner's.
    for (const failure of [
      new ApiProblem(400, { code: 'validation' }),
      new ApiProblem(503, { code: 'server-error' }),
    ]) {
      await act(async () => void (await result.current.startEditing(() => Promise.reject(failure))));
      expect(result.current.problem).toBeUndefined();
    }
  });

  it('sends the other way of taking the lock after a renewal from a lapse, so its reason is not dropped (1.1 PR 3)', async () => {
    const r = routes();
    const amend = vi.fn(async () => void r.calls.push('amend'));
    const { result } = renderHook(() => useRecordLock('thing:1', 120, r));
    await act(async () => void (await result.current.startEditing()));
    await act(async () => void vi.advanceTimersByTime(121_000));
    expect(result.current.mode).toBe('lapsed');

    r.calls.length = 0;
    await act(async () => void (await result.current.startEditing(amend)));
    expect(r.calls).toEqual(['renew', 'amend']);
    expect(result.current.mode).toBe('editing');
  });

  it('releases a lock this tab took when the screen goes away, and not one it did not take', async () => {
    const r = routes();
    const first = renderHook(() => useRecordLock('thing:1', 600, r));
    first.unmount();
    expect(fetch).not.toHaveBeenCalled();

    const second = renderHook(() => useRecordLock('thing:1', 600, r));
    await act(() => second.result.current.startEditing());
    second.unmount();
    expect(fetch).toHaveBeenCalledWith(
      '/api/v1/things/1/lock',
      expect.objectContaining({ method: 'DELETE', keepalive: true }),
    );
  });

  it("states the page's agency on the release it sends when the tab closes (classic B0, D12)", async () => {
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-1', 'agency-a');
    try {
      const { result } = renderHook(() => useRecordLock('thing:1', 600, routes()));
      await act(() => result.current.startEditing());
      window.dispatchEvent(new Event('pagehide'));
      expect(fetch).toHaveBeenCalledWith(
        '/api/v1/things/1/lock',
        expect.objectContaining({
          method: 'DELETE',
          keepalive: true,
          headers: expect.objectContaining({ 'X-Active-Agency': 'agency-a' }),
        }),
      );
    } finally {
      sessionEvents.setUser(undefined);
    }
  });

  it('sends one release when Release is pressed and the screen is left before it answers', async () => {
    const r = routes();
    // The release is still on its way (as when the next page load follows the click at once).
    r.release = vi.fn(() => new Promise<never>(() => undefined));
    const { result, unmount } = renderHook(() => useRecordLock('thing:1', 600, r));
    await act(() => result.current.startEditing());
    act(() => void result.current.stopEditing());
    unmount();
    window.dispatchEvent(new Event('pagehide'));
    expect(r.release).toHaveBeenCalledTimes(1);
    // Leaving sends no second release: the one under way is sent with keepalive and outlives the page (api/client.ts).
    expect(fetch).not.toHaveBeenCalled();
  });

  it('ends editing when the server refuses a renewal, but keeps editing through a network failure', async () => {
    const { ApiProblem } = await import('../api/problems');
    const r = routes();
    const { result } = renderHook(() => useRecordLock('thing:1', 60, r));
    await act(() => result.current.startEditing());

    r.renew = vi.fn(async () => {
      throw new TypeError('Failed to fetch');
    });
    await act(async () => vi.advanceTimersByTime(21_000));
    await act(async () => result.current.noteActivity());
    expect(result.current.mode).toBe('editing');

    r.renew = vi.fn(async () => {
      throw new ApiProblem(429, { code: 'rate-limited' });
    });
    await act(async () => result.current.noteActivity());
    expect(result.current.mode).toBe('editing'); // rate limited is not a refusal

    r.renew = vi.fn(async () => {
      throw new ApiProblem(409, { code: 'record.lock.required' });
    });
    await act(async () => vi.advanceTimersByTime(21_000));
    await act(async () => result.current.noteActivity());
    expect(result.current.mode).toBe('lost');
    expect(result.current.problem?.code).toBe('record.lock.required');
  });

  it('keeps editing when a renewal is refused because the session is in another agency (classic B0, D14, D17)', async () => {
    const r = routes();
    const { result } = renderHook(() => useRecordLock('thing:1', 60, r));
    await act(() => result.current.startEditing());

    r.renew = vi.fn(async () => {
      throw new ApiProblem(409, { code: 'agency-changed' });
    });
    await act(async () => vi.advanceTimersByTime(21_000));
    await act(async () => result.current.noteActivity());
    // Nothing ran on the server: the lock is still this user's, so editing goes on until the user chooses (D17).
    expect(result.current.mode).toBe('editing');
    expect(result.current.problem).toBeUndefined();
    // A write waiting on the renewal is not sent meanwhile.
    await expect(lockEvents.confirmBeforeWrite('/api/v1/things/1')).rejects.toMatchObject({ code: 'agency-changed' });

    // Back in the page's agency, the next renewal carries on as before.
    r.renew = vi.fn(async () => void r.calls.push('renew'));
    await act(async () => vi.advanceTimersByTime(21_000));
    await act(async () => result.current.noteActivity());
    expect(r.renew).toHaveBeenCalledTimes(1);
    expect(result.current.mode).toBe('editing');
  });

  it('keeps editing when a renewal is answered session-locked, and renews again after the unlock (roadmap 1.5 PR 3b)', async () => {
    const r = routes();
    const { result } = renderHook(() => useRecordLock('thing:1', 60, r));
    await act(() => result.current.startEditing());

    r.renew = vi.fn(async () => {
      throw new ApiProblem(401, { status: 401, code: 'session-locked' });
    });
    await act(async () => vi.advanceTimersByTime(21_000));
    await act(async () => result.current.noteActivity());
    // A failed renewal, as offline: the edit goes on under the lock screen, and is not ended as refused.
    expect(result.current.mode).toBe('editing');
    expect(result.current.problem).toBeUndefined();
    // A write waiting on the renewal is not sent meanwhile.
    await expect(lockEvents.confirmBeforeWrite('/api/v1/things/1')).rejects.toMatchObject({ code: 'session-locked' });

    // Unlocked: the next input renews the lock as before.
    r.renew = vi.fn(async () => void r.calls.push('renew'));
    await act(async () => result.current.noteActivity());
    expect(r.renew).toHaveBeenCalledTimes(1);
    expect(result.current.mode).toBe('editing');
  });

  it('does not take the lock again after a lapse when the renewal that asks about a take-over was refused for agency-changed', async () => {
    const r = routes();
    const { result } = renderHook(() => useRecordLock('thing:1', 60, r));
    await act(() => result.current.startEditing());
    await act(async () => vi.advanceTimersByTime(61_000));
    expect(result.current.mode).toBe('lapsed');

    r.renew = vi.fn(async () => {
      throw new ApiProblem(409, { code: 'agency-changed' });
    });
    r.calls.length = 0;
    await act(async () => void (await result.current.startEditing()));
    // Nothing was asked of the server about a take-over: no lock is taken over values that may be stale.
    expect(r.calls).not.toContain('acquire');
    expect(result.current.mode).toBe('lapsed');
    expect(result.current.problem?.code).toBe('agency-changed');
  });

  it('tells the screen to re-read the record when the lock changes hands', async () => {
    const r = routes();
    const changed = vi.fn();
    const { result } = renderHook(() => useRecordLock('thing:1', 600, r, changed));
    await act(() => result.current.startEditing());
    expect(changed).toHaveBeenCalledTimes(1);
    await act(() => result.current.stopEditing());
    expect(r.release).toHaveBeenCalled();
    expect(changed).toHaveBeenCalledTimes(2);
    expect(result.current.mode).toBe('view');
  });

  it('releases a lock that is granted after the screen went away', async () => {
    const r = routes();
    let grant!: () => void;
    r.acquire = vi.fn(
      () =>
        new Promise<void>((resolve) => {
          grant = () => {
            r.calls.push('acquire');
            resolve();
          };
        }),
    );
    const { result, unmount } = renderHook(() => useRecordLock('thing:1', 600, r));
    let started!: Promise<boolean>;
    act(() => {
      started = result.current.startEditing();
    });
    unmount(); // left while the lock was being asked for: nothing to release yet
    expect(r.release).not.toHaveBeenCalled();
    await act(async () => {
      grant();
      expect(await started).toBe(false);
    });
    expect(r.calls).toEqual(['acquire', 'release']);
  });

  it('does not release on leaving while another tab is editing the same record', async () => {
    const r = routes();
    const other = renderHook(() => useRecordLock('thing:2', 600, routes()));
    await act(() => other.result.current.startEditing());
    const mine = renderHook(() => useRecordLock('thing:2', 600, r));
    await act(() => mine.result.current.startEditing());
    act(() => TestChannel.deliverAll()); // the two editors learn of each other
    mine.unmount();
    expect(fetch).not.toHaveBeenCalled();
    other.unmount();
  });

  it('tells the other editors when it leaves, so their later leave can release', async () => {
    const theirs = renderHook(() => useRecordLock('thing:3', 600, routes()));
    await act(() => theirs.result.current.startEditing());
    const mine = renderHook(() => useRecordLock('thing:3', 600, routes()));
    await act(() => mine.result.current.startEditing());
    act(() => TestChannel.deliverAll());
    mine.unmount(); // another editor is still there: no release
    expect(fetch).not.toHaveBeenCalled();
    act(() => TestChannel.deliverAll()); // theirs hears that mine stopped
    theirs.unmount(); // the last editor leaves: it releases
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it('tells the other editors it stopped as soon as Release is pressed, though it leaves before the answer', async () => {
    const theirs = renderHook(() => useRecordLock('thing:4', 600, routes()));
    await act(() => theirs.result.current.startEditing());
    const r = routes();
    r.release = vi.fn(() => new Promise<never>(() => undefined));
    const mine = renderHook(() => useRecordLock('thing:4', 600, r));
    await act(() => mine.result.current.startEditing());
    act(() => TestChannel.deliverAll());
    act(() => void mine.result.current.stopEditing());
    mine.unmount();
    act(() => TestChannel.deliverAll()); // theirs hears that mine stopped
    theirs.unmount(); // the last editor leaves: it releases
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  describe('take-over', () => {
    const heldBy = (userId: string) =>
      new ApiProblem(409, { code: 'record.locked', lockedBy: { userId }, canTakeOver: true });
    /** Routes for a record u2 holds: Modify is refused naming u2 until a take-over goes through; then it is ours. */
    const heldByU2 = () => {
      let ours = false;
      return {
        ...routes(),
        acquire: vi.fn<() => Promise<unknown>>(async () => {
          if (!ours) throw heldBy('u2');
        }),
        takeOver: vi.fn<(reason: string) => Promise<unknown>>(async () => {
          ours = true;
        }),
      };
    };
    const takenOver = new ApiProblem(409, {
      code: 'record.lock.ownership',
      takenOver: { userId: 'u3', displayName: 'S. Patel', takenAt: '2026-11-26T18:05:00+00:00', reason: 'Off shift' },
    });

    it('is offered for the record types whose API can take a lock over, from the lock route alone', () => {
      const incidents = renderHook(() =>
        useRecordLock('incident:1', 600, { ...routes(), releaseUrl: '/api/v1/incidents/1/lock' }),
      );
      expect(incidents.result.current.takeOver).toBeTypeOf('function');
      const cases = renderHook(() => useRecordLock('case:1', 600, { ...routes(), releaseUrl: '/api/v1/cases/1/lock' }));
      expect(cases.result.current.takeOver).toBeUndefined();
    });

    it('edits only after the record is read again, and releases on leaving like a lock it acquired', async () => {
      let reread: () => void = () => {};
      const changed = vi.fn(() => new Promise<void>((resolve) => (reread = resolve)));
      const r = heldByU2();
      const { result, unmount } = renderHook(() => useRecordLock('thing:1', 600, r, changed));
      let done = false;
      await act(async () => {
        void result.current.takeOver?.('Off shift', 'u2').then(() => (done = true));
      });
      // With the holder the user confirmed, so the server refuses if someone else holds the lock by then.
      expect(r.takeOver).toHaveBeenCalledWith('Off shift', 'u2');
      expect(result.current.mode).toBe('view');
      expect(done).toBe(false);
      await act(async () => reread());
      expect(done).toBe(true);
      expect(result.current.mode).toBe('editing');
      unmount();
      expect(fetch).toHaveBeenCalledWith('/api/v1/things/1/lock', expect.objectContaining({ method: 'DELETE' }));
    });

    it('keeps a refused take-over as the problem and reads the record again, but leaves a refused reason to the form', async () => {
      const changed = vi.fn();
      const r = heldByU2();
      const { result } = renderHook(() => useRecordLock('thing:1', 600, r, changed));

      r.takeOver.mockRejectedValueOnce(new ApiProblem(400, { code: 'validation' }));
      await act(async () => expect(result.current.takeOver?.('x', 'u2')).rejects.toBeInstanceOf(ApiProblem));
      expect(result.current.problem).toBeUndefined();
      expect(changed).not.toHaveBeenCalled();

      // Rate limited or the server failing: worth sending again from the dialog, so the offer stays.
      r.takeOver.mockRejectedValueOnce(new ApiProblem(503, { code: 'server-error' }));
      await act(async () => expect(result.current.takeOver?.('x', 'u2')).rejects.toBeInstanceOf(ApiProblem));
      expect(result.current.problem).toBeUndefined();

      r.takeOver.mockRejectedValueOnce(new ApiProblem(403, { code: 'forbidden' }));
      await act(async () => expect(result.current.takeOver?.('x', 'u2')).rejects.toBeInstanceOf(ApiProblem));
      expect(result.current.problem?.code).toBe('forbidden');
      expect(changed).toHaveBeenCalledTimes(1);
      expect(result.current.mode).toBe('view');
    });

    it('takes over only the holder the user confirmed: freed meanwhile it simply locks, taken by someone else it stops', async () => {
      const r = heldByU2();
      const { result } = renderHook(() => useRecordLock('thing:1', 600, r));

      r.acquire.mockRejectedValueOnce(heldBy('u9')); // u2 released and u9 locked it since
      await act(async () => expect(result.current.takeOver?.('About u2', 'u2')).rejects.toBeInstanceOf(ApiProblem));
      expect(r.takeOver).not.toHaveBeenCalled();
      expect(result.current.problem?.problem.lockedBy?.userId).toBe('u9');
      expect(result.current.mode).toBe('view');

      r.acquire.mockResolvedValueOnce(undefined); // released, and nobody has it
      await act(async () => expect(await result.current.takeOver?.('About u2', 'u2')).toBe('acquired'));
      expect(r.takeOver).not.toHaveBeenCalled();
      expect(result.current.mode).toBe('editing');
    });

    it('takes the free lock with the reason where taking it needs one, and takes over with it when held (1.1 PR 3)', async () => {
      const r = heldByU2();
      const withReason = vi.fn(async (reason: string) => void r.calls.push(`reason:${reason}`));
      const { result } = renderHook(() => useRecordLock('thing:1', 600, { ...r, acquireWithReason: withReason }));

      // Released since the refusal: the free lock is taken with the reason typed for the take-over, not plainly.
      await act(async () => expect(await result.current.takeOver?.('Fix the address', 'u2')).toBe('acquired'));
      expect(withReason).toHaveBeenCalledWith('Fix the address');
      expect(r.acquire).not.toHaveBeenCalled();
      expect(r.takeOver).not.toHaveBeenCalled();
      expect(result.current.mode).toBe('editing');

      // Still u2's: their lock is taken over with the reason, then locked again as the holder.
      await act(async () => void (await result.current.stopEditing()));
      withReason.mockRejectedValueOnce(heldBy('u2'));
      await act(async () => expect(await result.current.takeOver?.('Fix the address', 'u2')).toBe('taken-over'));
      expect(r.takeOver).toHaveBeenCalledWith('Fix the address', 'u2');
      expect(r.acquire).toHaveBeenCalledTimes(1);
    });

    it('ends editing when the server refuses another request about this record for the lock', async () => {
      const r = { ...routes(), releaseUrl: '/api/v1/incidents/abc/lock' };
      const { result } = renderHook(() => useRecordLock('incident:abc', 600, r));

      act(() => lockEvents.reportProblem(takenOver, 'http://localhost/api/v1/incidents/abc'));
      expect(result.current.mode).toBe('view'); // not editing: nothing to lose

      await act(() => result.current.startEditing());
      act(() => lockEvents.reportProblem(takenOver, 'http://localhost/api/v1/incidents/other'));
      act(() => lockEvents.reportProblem(takenOver, 'http://localhost/api/v1/incidents/abc/lock/renew'));
      act(() =>
        lockEvents.reportProblem(
          new ApiProblem(422, { code: 'incident.closed' }),
          'http://localhost/api/v1/incidents/abc',
        ),
      );
      expect(result.current.mode).toBe('editing');

      act(() => lockEvents.reportProblem(takenOver, 'http://localhost/api/v1/incidents/abc'));
      expect(result.current.mode).toBe('lost');
      expect(result.current.takenOver?.displayName).toBe('S. Patel');
    });

    it('says so when a release is refused because the lock was taken over, and releases nothing once lost', async () => {
      const r = routes();
      const { result } = renderHook(() => useRecordLock('thing:1', 600, r));
      await act(() => result.current.startEditing());
      r.release = vi.fn(async () => Promise.reject(takenOver));
      await act(() => result.current.stopEditing());
      expect(result.current.mode).toBe('lost');
      expect(result.current.takenOver?.reason).toBe('Off shift');

      await act(() => result.current.stopEditing());
      expect(r.release).toHaveBeenCalledTimes(1);
      expect(result.current.mode).toBe('view');
      expect(result.current.takenOver).toBeUndefined();
    });

    it('confirms the lock before another write about the record, and stops the write once it was taken over', async () => {
      const r = { ...routes(), releaseUrl: '/api/v1/names/n1/lock' };
      const { result } = renderHook(() => useRecordLock('name:n1', 600, r));
      // Not editing: writes go out unchecked.
      await lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/n1');
      expect(r.renew).not.toHaveBeenCalled();

      await act(() => result.current.startEditing());
      await act(() => lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/n1'));
      await act(() => lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/n1/lock'));
      await act(() => lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/other'));
      expect(r.renew).toHaveBeenCalledTimes(1); // only the write about this record, not the lock's own steps

      // Taken over and released since: the server would take the save, so the lock is confirmed first.
      r.renew = vi.fn(async () => Promise.reject(takenOver));
      await act(() =>
        expect(lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/n1')).rejects.toBe(takenOver),
      );
      expect(result.current.mode).toBe('lost');
      expect(result.current.takenOver?.displayName).toBe('S. Patel');
      await lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/n1'); // lost: nothing held any more
      expect(r.renew).toHaveBeenCalledTimes(1);
    });

    it('lets a write the server takes without the lock go out unconfirmed, as the area names it (a warrant’s history)', async () => {
      const r = {
        ...routes(),
        releaseUrl: '/api/v1/warrants/w1/lock',
        writesWithoutLock: (sub: string) => sub.startsWith('/service'),
      };
      r.renew = vi.fn(async () => Promise.reject(takenOver));
      const { result } = renderHook(() => useRecordLock('warrant:w1', 600, r));
      await act(() => result.current.startEditing());
      // Recorded without the lock (D26): no renewal, nothing refused, even though the lock was taken over.
      await act(() => lockEvents.confirmBeforeWrite('http://localhost/api/v1/warrants/w1/service'));
      expect(r.renew).not.toHaveBeenCalled();
      expect(result.current.mode).toBe('editing');
      // A write the lock covers is still confirmed first, and refused.
      await act(() =>
        expect(lockEvents.confirmBeforeWrite('http://localhost/api/v1/warrants/w1/links')).rejects.toBe(takenOver),
      );
    });

    it('edits again after a take-over only from the newest version', async () => {
      const r = routes();
      const { result } = renderHook(() => useRecordLock('thing:1', 600, r));
      await act(() => result.current.startEditing());
      r.renew = vi.fn(async () => Promise.reject(takenOver));
      await act(() => result.current.keepEditing());
      expect(result.current.mode).toBe('lost');

      await act(async () => expect(await result.current.startEditing()).toBe(false));
      expect(r.acquire).toHaveBeenCalledTimes(1); // the first Modify only
      expect(result.current.takenOver).toBeDefined();

      await act(() => result.current.stopEditing());
      await act(async () => expect(await result.current.startEditing()).toBe(true));
    });

    it('stays in the lapsed state when Modify again is refused, so the edit on screen stays protected', async () => {
      const r = routes();
      const { result } = renderHook(() => useRecordLock('thing:1', 60, r));
      await act(() => result.current.startEditing());
      await act(async () => vi.advanceTimersByTime(61_000));
      expect(result.current.mode).toBe('lapsed');
      r.renew = vi.fn(async () => Promise.reject(new ApiProblem(409, { code: 'record.lock.required' })));
      r.acquire = vi.fn(async () => Promise.reject(new ApiProblem(409, { code: 'record.locked' })));
      await act(async () => void (await result.current.startEditing()));
      expect(result.current.mode).toBe('lapsed');
      expect(result.current.problem?.code).toBe('record.locked');
    });

    it('asks before Modify again whether the lapsed lock was taken over, and never re-locks over the new holder’s work', async () => {
      const r = routes();
      const { result } = renderHook(() => useRecordLock('thing:1', 60, r));
      await act(() => result.current.startEditing());
      await act(async () => vi.advanceTimersByTime(61_000)); // idle: lapsed here, taken over, saved and released there
      expect(result.current.mode).toBe('lapsed');
      r.renew = vi.fn(async () => Promise.reject(takenOver));
      await act(async () => expect(await result.current.startEditing()).toBe(false));
      expect(r.acquire).toHaveBeenCalledTimes(1); // the first Modify only: the free lock is not taken again
      expect(result.current.mode).toBe('lost');
      expect(result.current.takenOver?.displayName).toBe('S. Patel');
    });

    it('lets go of a lock it took over after the screen was left', async () => {
      let answer: () => void = () => {};
      const r = { ...heldByU2(), takeOver: vi.fn(() => new Promise<void>((resolve) => (answer = resolve))) };
      const { result, unmount } = renderHook(() => useRecordLock('thing:1', 600, r));
      let sent: Promise<unknown> | undefined;
      act(() => {
        sent = result.current.takeOver?.('Off shift', 'u2');
      });
      await act(async () => {}); // the lock is asked for first
      unmount();
      answer();
      await act(async () => sent);
      expect(r.takeOver).toHaveBeenCalledTimes(1);
      expect(r.release).toHaveBeenCalledTimes(1);
    });

    it('does not take a lapsed lock again when it cannot ask whether it was taken over', async () => {
      const r = routes();
      const { result } = renderHook(() => useRecordLock('thing:1', 60, r));
      await act(() => result.current.startEditing());
      await act(async () => vi.advanceTimersByTime(61_000));
      r.renew = vi.fn(async () => Promise.reject(new TypeError('Failed to fetch')));
      await act(async () => expect(await result.current.startEditing()).toBe(false));
      expect(r.acquire).toHaveBeenCalledTimes(1); // the first Modify only
      expect(result.current.mode).toBe('lapsed');
      expect(result.current.problem?.problem.detail).toMatch(/could not say whether your lock was taken over/);

      r.renew = vi.fn(async () => Promise.reject(new ApiProblem(503, { code: 'server-error' })));
      await act(async () => expect(await result.current.startEditing()).toBe(false));
      expect(r.acquire).toHaveBeenCalledTimes(1);
      expect(result.current.problem?.code).toBe('server-error');
    });

    it('does not send a write while the lock it is made under cannot be confirmed, and keeps editing', async () => {
      const r = { ...routes(), releaseUrl: '/api/v1/names/n2/lock' };
      const { result } = renderHook(() => useRecordLock('name:n2', 600, r));
      await act(() => result.current.startEditing());
      const offline = new TypeError('Failed to fetch');
      r.renew = vi.fn(async () => Promise.reject(offline));
      await act(() => expect(lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/n2')).rejects.toBe(offline));
      expect(result.current.mode).toBe('editing');
      r.renew = vi.fn(async () => undefined);
      await act(() => lockEvents.confirmBeforeWrite('http://localhost/api/v1/names/n2'));
    });

    it('starts waiting for the newest read only once the lock is this user’s', async () => {
      let answer: () => void = () => {};
      const base = heldByU2();
      const r = {
        ...base,
        takeOver: vi.fn(
          () =>
            new Promise<void>((resolve) => {
              answer = () => {
                void base.takeOver('x'); // the lock is ours from here
                resolve();
              };
            }),
        ),
      };
      const { result } = renderHook(() => useRecordLock('thing:1', 600, r));
      const wait = vi.fn(async () => undefined);
      let sent: Promise<unknown> | undefined;
      act(() => {
        sent = result.current.takeOver?.('Off shift', 'u2', wait);
      });
      await act(async () => {});
      expect(wait).not.toHaveBeenCalled(); // the take-over is still on its way
      answer();
      await act(async () => sent);
      expect(wait).toHaveBeenCalledTimes(1);
      expect(result.current.mode).toBe('editing');
    });

    it('locks again as the holder right after a take-over, so an older take-over of this user’s lock is not reported', async () => {
      const r = heldByU2();
      const { result } = renderHook(() => useRecordLock('thing:1', 600, r));
      await act(async () => expect(await result.current.takeOver?.('Off shift', 'u2')).toBe('taken-over'));
      expect(r.acquire).toHaveBeenCalledTimes(2); // the check before, and the lock after
      expect(result.current.mode).toBe('editing');
    });

    it('says so when the lock changes hands in the moment after the take-over', async () => {
      const r = heldByU2();
      r.takeOver.mockImplementationOnce(async () => {
        r.acquire.mockRejectedValueOnce(heldBy('u9')); // u9 takes it over at once
      });
      const { result } = renderHook(() => useRecordLock('thing:1', 600, r));
      await act(async () => expect(result.current.takeOver?.('Off shift', 'u2')).rejects.toBeInstanceOf(ApiProblem));
      expect(result.current.mode).toBe('view');
      expect(result.current.problem?.problem.lockedBy?.userId).toBe('u9');
    });
  });
});
