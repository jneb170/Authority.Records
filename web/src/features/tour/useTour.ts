// What the tour's buttons do: begin, move to a stop, set it aside, finish, start over. The Start here panel and the
// bar share it, so the two always agree on where the visitor is (tourProgress.ts).
import { useQueryClient } from '@tanstack/react-query';
import { useRouter } from '@tanstack/react-router';
import { flushSync } from 'react-dom';
import { claimFocus, requestHeadingFocus } from '../../layout/focusHeading';
import { firstStop, indexOfStop, stops, type OpenScreen, type StopId, type TourStop } from './stops';
import { forgetOpening, onScreen, openMarked } from './tourPlace';
import { setTourProgress, useTourProgress, type TourProgress } from './tourProgress';

/** The bar's heading, which takes the focus when a stop opens: the stop's name and words are read from there. */
let barHeading: HTMLElement | null = null;

export function setBarHeading(heading: HTMLElement | null): void {
  barHeading = heading;
}

/** Gives the bar's heading the focus, in place: its name and the stop's words are read out. */
export function focusBar(): void {
  claimFocus(barHeading, true);
}

/**
 * The press asked for last. A press overtaken by a later one, or by the visitor leaving the tour, does nothing more:
 * otherwise the slower lookup lands last, on a screen that is not the stop the bar names.
 */
let asked = 0;

/** Home as a screen of the tour, where finishing it ends. */
const home = { screen: 'home' };
const openHome: OpenScreen = (router, state) => router.navigate({ to: '/', state });

export interface Tour {
  progress: TourProgress;
  stop: TourStop;
  /** The stop's place, from 1, and how many there are. */
  number: number;
  total: number;
  /** Opens a stop: its screen unless that is the one open, then the bar moves to it and takes the focus. */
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

  /**
   * Opens a screen of the tour unless it is the one open, and says whether the visitor got there. The bar moves only
   * then: a visitor who keeps the form they were asked about is still at the stop they were at, on the page they were on.
   */
  const arrive = async (at: Pick<TourStop, 'screen' | 'path' | 'find'>, then: () => void): Promise<boolean> => {
    const mine = ++asked;
    forgetOpening();
    let drawn: Promise<void> | undefined;
    if (at.screen && at.find && !onScreen(at)) {
      const from = router.history.location.pathname;
      const open = await at.find(queryClient);
      // Gone elsewhere while the record was being looked up: the visitor's own move stands.
      if (mine !== asked || router.history.location.pathname !== from) return false;
      ({ drawn } = await openMarked(router, at.screen, open));
      if (mine !== asked) return false;
    }
    // Drawn at once: the bar's heading must say the new stop by the time it takes the focus.
    flushSync(then);
    await drawn;
    // Gone on by a link before the page was drawn: the focus is the new page's.
    return mine === asked && onScreen(at);
  };

  const goTo = async (id: StopId) => {
    const at: TourStop = stops[indexOfStop(id)] ?? stops[0];
    const arrived = await arrive(at, () => setTourProgress({ status: 'on', stop: id }));
    // After the page is drawn, so its own heading does not take the focus back (layout/focusHeading.ts).
    if (arrived) focusBar();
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
      // Past the last stop: Home, where the panel says it is finished. The place goes back to the start, so "Take it
      // again" begins there.
      const arrived = await arrive({ ...home, find: () => Promise.resolve(openHome) }, () =>
        setTourProgress({ status: 'done', stop: firstStop }),
      );
      // The bar held the focus and is gone; Home's heading has it already where Home was opened.
      if (arrived && document.activeElement === document.body) requestHeadingFocus();
    },
    begin: () => goTo(firstStop),
    leave: () => {
      asked++;
      forgetOpening();
      setTourProgress({ status: 'left', stop: progress.stop });
      // The bar is gone, and the focus with it: the page's heading takes it, and the page stays where the visitor was
      // reading.
      const heading = document.querySelector<HTMLElement>('[data-page-heading]');
      if (heading && router.state.status !== 'pending') claimFocus(heading, true);
      // The stop's page is still on its way: its heading takes the focus when it is drawn.
      else requestHeadingFocus();
    },
    dismiss: () => setTourProgress({ status: 'dismissed', stop: firstStop }),
  };
}
