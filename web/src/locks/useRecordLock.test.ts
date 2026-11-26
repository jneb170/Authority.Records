import { act, renderHook } from '@testing-library/react';
import { useRecordLock, type LockRoutes } from './useRecordLock';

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

/**
 * Stands in for BroadcastChannel, which in Node delivers on its own schedule, so a test that slept for it could
 * flake on a busy machine. Messages queue as they are posted, for the channels open at that moment, and arrive
 * only when the test calls deliverAll().
 */
class TestChannel {
  static open = new Set<TestChannel>();
  static queue: { to: TestChannel[]; data: unknown }[] = [];

  static deliverAll() {
    for (let next = TestChannel.queue.shift(); next; next = TestChannel.queue.shift()) {
      const { to, data } = next;
      for (const c of to) if (TestChannel.open.has(c)) c.onmessage?.({ data } as MessageEvent);
    }
  }

  onmessage: ((event: MessageEvent) => void) | null = null;

  constructor(readonly name: string) {
    TestChannel.open.add(this);
  }

  postMessage(data: unknown) {
    const to = [...TestChannel.open].filter((c) => c !== this && c.name === this.name);
    TestChannel.queue.push({ to, data: structuredClone(data) });
  }

  close() {
    TestChannel.open.delete(this);
  }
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
      throw new ApiProblem(409, { code: 'record.lock.required' });
    });
    await act(async () => result.current.noteActivity());
    expect(result.current.mode).toBe('lost');
    expect(result.current.problem?.code).toBe('record.lock.required');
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
});
