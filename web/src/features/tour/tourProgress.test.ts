// The visitor's place in the tour, as the browser keeps it.
import { stops } from './stops';
import { forgetTourProgress, setTourProgress } from './tourProgress';
import { renderHook, act } from '@testing-library/react';
import { useTourProgress } from './tourProgress';

const key = 'authority.demoTour';

beforeEach(() => {
  window.localStorage.clear();
  forgetTourProgress();
});

describe('the tour’s place', () => {
  it('is new, at the first stop, in a browser that never saw the tour', () => {
    expect(renderHook(() => useTourProgress()).result.current).toEqual({ status: 'new', stop: stops[0].id });
  });

  it('is kept as the stop’s name and the state, nothing else', () => {
    setTourProgress({ status: 'left', stop: 'arrest' });
    expect(window.localStorage.getItem(key)).toBe('{"status":"left","stop":"arrest"}');
    forgetTourProgress();
    expect(renderHook(() => useTourProgress()).result.current).toEqual({ status: 'left', stop: 'arrest' });
  });

  it.each([
    ['not JSON', 'oops'],
    ['another shape', '[1,2]'],
    ['a state it does not know', '{"status":"paused","stop":"arrest"}'],
  ])('starts over on %s', (_, value) => {
    window.localStorage.setItem(key, value);
    expect(renderHook(() => useTourProgress()).result.current).toEqual({ status: 'new', stop: stops[0].id });
  });

  it('keeps the state and goes to the first stop when the stop is gone from the tour', () => {
    window.localStorage.setItem(key, '{"status":"left","stop":"a-stop-of-last-year"}');
    expect(renderHook(() => useTourProgress()).result.current).toEqual({ status: 'left', stop: stops[0].id });
  });

  it('follows another tab of the same browser', () => {
    const { result } = renderHook(() => useTourProgress());
    act(() => {
      window.localStorage.setItem(key, '{"status":"on","stop":"evidence"}');
      window.dispatchEvent(new StorageEvent('storage', { key }));
    });
    expect(result.current).toEqual({ status: 'on', stop: 'evidence' });
  });
});
