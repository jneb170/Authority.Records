// What the tour's buttons do: begin, move to a stop, set it aside, finish, start over. The Start here panel and the
// bar share it, so the two always agree on where the visitor is (tourProgress.ts).
import { useQueryClient } from '@tanstack/react-query';
import { useRouter } from '@tanstack/react-router';
import { flushSync } from 'react-dom';
import { claimFocus, requestHeadingFocus } from '../../layout/focusHeading';
import { firstStop, indexOfStop, stops, type StopId, type TourStop } from './stops';
import { openScreen, screenOpen } from './tourPlace';
import { setTourProgress, useTourProgress, type TourProgress } from './tourProgress';

/** The bar's heading, which takes the focus when a stop opens: the stop's name and words are read from there. */
let barHeading: HTMLElement | null = null;

export function setBarHeading(heading: HTMLElement | null): void {
  barHeading = heading;
}

/**
 * One screen is opened at a time, and only for the stop asked for last: a second press while a stop's record is still
 * being looked up waits for that screen, and a press overtaken by a later one opens nothing. Otherwise the slower
 * lookup lands last, on a screen that is not the stop the bar names.
 */
let asked = 0;
let opened: Promise<void> = Promise.resolve();

export interface Tour {
  progress: TourProgress;
  stop: TourStop;
  /** The stop's place, from 1, and how many there are. */
  number: number;
  total: number;
  /** Opens a stop: its screen unless that is the one open, then the focus to the bar. */
  goTo: (id: StopId) => Promise<void>;
  /** The stop before or after the one the visitor is at; past the last, the tour is finished. */
  step: (by: 1 | -1) => Promise<void>;
  /** From the first stop. */
  begin: () => Promise<void>;
  /** Puts the bar away and keeps the place. */
  leave: () => void;
  /** "Not now", before beginning. */
  dismiss: () => void;
}

export function useTour(): Tour {
  const router = useRouter();
  const queryClient = useQueryClient();
  const progress = useTourProgress();
  const index = indexOfStop(progress.stop);

  const goTo = async (id: StopId) => {
    const stop: TourStop = stops[indexOfStop(id)] ?? stops[0];
    // Drawn at once: the bar's heading must say the new stop by the time it takes the focus.
    flushSync(() => setTourProgress({ status: 'on', stop: id }));
    const mine = ++asked;
    const { screen, open } = stop;
    const landed = opened.then(async () => {
      if (mine !== asked) return;
      if (screen && open && screenOpen() !== screen)
        await openScreen(() => open({ router, queryClient, state: { tourScreen: screen } }));
    });
    // A screen that failed to open does not hold the next one back.
    opened = landed.catch(() => undefined);
    await landed;
    // After the screen landed, so the page's own heading does not take the focus back (layout/focusHeading.ts).
    if (mine === asked) claimFocus(barHeading, true);
  };

  return {
    progress,
    stop: stops[index] ?? stops[0],
    number: index + 1,
    total: stops.length,
    goTo,
    step: async (by) => {
      const next = stops[index + by];
      if (next) return goTo(next.id);
      if (by < 0) return;
      // Past the last stop: finished, and back to Home, where the panel says so. The place goes back to the start, so
      // "Take it again" begins there.
      asked++;
      setTourProgress({ status: 'done', stop: firstStop });
      // After a screen still on its way, so Home is where the visitor ends up.
      await opened;
      await router.navigate({ to: '/' });
    },
    begin: () => goTo(firstStop),
    leave: () => {
      asked++;
      setTourProgress({ status: 'left', stop: progress.stop });
      // The bar is gone, and the focus with it: the page's heading takes it, as after a navigation.
      requestHeadingFocus();
    },
    dismiss: () => setTourProgress({ status: 'dismissed', stop: firstStop }),
  };
}
