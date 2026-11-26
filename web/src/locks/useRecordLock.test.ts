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

describe('useRecordLock', () => {
  beforeEach(() => {
    vi.useFakeTimers();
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
});
