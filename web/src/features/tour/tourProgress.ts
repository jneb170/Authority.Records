// Where a demo visitor is in the guided tour, kept in this browser so that a visitor who leaves can pick it up again.
// Each "Explore the live demo" press makes a new visitor account, so the server has nothing to remember a returning
// visitor by: the place is the browser's, not the account's. It holds a stop's name and a word for the state, never a
// record. This is the one file of the tour that touches browser storage (roadmap 1.23, rule R8).
import { useSyncExternalStore } from 'react';
import { firstStop, isStop, type StopId } from './stops';

/**
 * `new`: never begun. `on`: the visitor is walking it, and the bar shows on every screen. `left`: begun and set aside.
 * `done`: finished. `dismissed`: the visitor said "Not now" before beginning.
 */
export type TourStatus = 'new' | 'on' | 'left' | 'done' | 'dismissed';

export interface TourProgress {
  status: TourStatus;
  /** The stop the visitor is at, or was at when they left. */
  stop: StopId;
}

const key = 'authority.demoTour';
const statuses: readonly TourStatus[] = ['new', 'on', 'left', 'done', 'dismissed'];
const fresh: TourProgress = { status: 'new', stop: firstStop };

function read(): TourProgress {
  try {
    const stored: unknown = JSON.parse(window.localStorage.getItem(key) ?? 'null');
    if (stored === null || typeof stored !== 'object') return fresh;
    const { status, stop } = stored as Record<string, unknown>;
    if (!statuses.includes(status as TourStatus)) return fresh;
    // A stop this version does not have (the tour changed since the visit): the visitor is where they were in the
    // state they were in, from the first stop.
    return { status: status as TourStatus, stop: isStop(stop) ? stop : firstStop };
  } catch {
    // Storage blocked, or something else wrote there: the tour starts over.
    return fresh;
  }
}

let current: TourProgress | undefined;
const listeners = new Set<() => void>();

function snapshot(): TourProgress {
  current ??= read();
  return current;
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  // Another tab of the same browser moved on: this one follows.
  const onStorage = (event: StorageEvent) => {
    if (event.key !== null && event.key !== key) return;
    current = read();
    listener();
  };
  window.addEventListener('storage', onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', onStorage);
  };
}

/** Moves the tour, here and in what the browser keeps. */
export function setTourProgress(next: TourProgress): void {
  current = next;
  try {
    window.localStorage.setItem(key, JSON.stringify(next));
  } catch {
    // Storage blocked: the tour works until the page is closed, and starts over next time.
  }
  for (const listener of listeners) listener();
}

/** The visitor's place in the tour, re-rendering when it moves. */
export function useTourProgress(): TourProgress {
  return useSyncExternalStore(subscribe, snapshot);
}

/** For tests: forgets what was read, so the next read is the storage's. */
export function forgetTourProgress(): void {
  current = undefined;
}
