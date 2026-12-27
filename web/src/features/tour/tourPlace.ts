// Whether the screen that is open is the one the tour opened for a stop. The tour marks the history entry it opens, so
// the mark goes where the entry goes: it is still there after Back or a reload, and gone on any page the visitor
// wanders off to, where the bar then offers the way back. Two stops on one screen do not open it twice.
import { useSyncExternalStore } from 'react';
import type { RegisteredRouter } from '@tanstack/react-router';
import type { OpenScreen, TourStop } from './stops';

declare module '@tanstack/history' {
  interface HistoryState {
    /** The tour stop's screen this entry was opened for (features/tour/stops.ts). */
    tourScreen?: string;
  }
}

let history: RegisteredRouter['history'] | undefined;
const listeners = new Set<() => void>();
const notify = () => {
  for (const listener of listeners) listener();
};

/** Follows the browser's address until the function it returns is called. */
export function followAddress(router: RegisteredRouter): () => void {
  history = router.history;
  const stop = router.history.subscribe(notify);
  notify();
  return () => {
    stop();
    history = undefined;
  };
}

/** True while the stop's screen is the one open. A stop with no screen is on any screen. */
export function onScreen({ screen, path }: Pick<TourStop, 'screen' | 'path'>): boolean {
  if (screen === undefined) return true;
  const open = history?.location;
  // The address may carry the app's base path before the route's.
  return (
    open !== undefined && (open.state.tourScreen === screen || (path !== undefined && open.pathname.endsWith(path)))
  );
}

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

/** `onScreen`, re-rendering when the visitor moves. */
export function useOnScreen(stop: Pick<TourStop, 'screen' | 'path'>): boolean {
  return useSyncExternalStore(subscribe, () => onScreen(stop));
}

let stopWaiting = () => {};

/**
 * Opens a screen, and resolves once its address is the one open, to what tells when its page is drawn. It never
 * resolves where the visitor stays: a form with typing in it asks first ("Leave without saving?"), and the router says
 * nothing of a refusal. So nothing may wait on it but the press that asked, which the next press forgets.
 */
export function openMarked(
  router: RegisteredRouter,
  screen: string,
  open: OpenScreen,
): Promise<{ drawn: Promise<void> }> {
  forgetOpening();
  return new Promise((resolve) => {
    let drawn: Promise<void> = Promise.resolve();
    stopWaiting = router.history.subscribe(() => {
      // Whatever moved the address, the wait is over: a visitor who stayed, then went elsewhere, is not taken to have
      // arrived when they later come by a page the tour opened before.
      forgetOpening();
      // A moment later: the address moves inside `open`, before `drawn` is its promise.
      if (router.history.location.state.tourScreen === screen) queueMicrotask(() => resolve({ drawn }));
    });
    drawn = open(router, { tourScreen: screen });
  });
}

/** The screen being opened, if any, is no longer waited for. */
export function forgetOpening(): void {
  stopWaiting();
  stopWaiting = () => {};
}
