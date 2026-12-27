// Whether the screen that is open is the one the tour opened for a stop. The tour marks the history entry it opens, so
// the mark goes where the entry goes: it is still there after Back or a reload, and gone on any page the visitor
// wanders off to, where the bar then offers the way back. Two stops on one screen do not open it twice.
import { useSyncExternalStore } from 'react';
import type { RegisteredRouter } from '@tanstack/react-router';

declare module '@tanstack/history' {
  interface HistoryState {
    /** The tour stop's screen this entry was opened for (features/tour/stops.ts). */
    tourScreen?: string;
  }
}

let history: RegisteredRouter['history'] | undefined;
/** The tour is opening a screen: until it lands, the visitor has not wandered. */
let opening = false;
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
    opening = false;
  };
}

/** The stop's screen the open history entry was opened for, if the tour opened it. */
export function screenOpen(): string | undefined {
  return history?.location.state.tourScreen;
}

/** Runs `open`, which opens a stop's screen; while it runs, the visitor counts as on their way there. */
export async function openScreen(open: () => Promise<void>): Promise<void> {
  opening = true;
  notify();
  try {
    await open();
  } finally {
    opening = false;
    notify();
  }
}

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

/** True while `screen` is the one open, re-rendering when the visitor moves. A stop with no screen is on any screen. */
export function useOnScreen(screen: string | undefined): boolean {
  return useSyncExternalStore(subscribe, () => screen === undefined || opening || screenOpen() === screen);
}
