// The tour's bar (demo only): while a visitor walks the tour, the stop they are at with Back and Next, on every
// screen, and over the page's corner what they are looking at, in a sentence or two. The bar is one line in the
// frame's action slot, stuck to the bottom of the screen (roadmap 1.23 D14), so the page keeps its scroll padding clear
// of it.
import { useEffect, useRef, useState } from 'react';
import { useRouter } from '@tanstack/react-router';
import { ChevronLeft, ChevronRight, CircleHelp, X } from 'lucide-react';
import type { CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { StickyActions } from '../../components/StickyActions';
import { followAddress, useOnScreen } from './tourPlace';
import { setBarHeading, useTour } from './useTour';
import styles from './tour.module.css';

const headingId = 'demo-tour-stop';
const wordsId = 'demo-tour-words';
const settleAfterMs = [150, 500, 1200, 2500];

/** What the stop is about on its screen: the card its heading names, or the heading. */
function partOf(section: string): Element | null {
  const heading = document.getElementById(section);
  return heading && (heading.closest(`[aria-labelledby~="${section}"]`) ?? heading);
}

/**
 * Outlines the part of the screen a stop is about and scrolls to it, once it is on the page: a record's screen draws
 * its sections after its data arrives. The outline is put back if the screen draws the part again.
 */
function useStopOutline(section: string | undefined) {
  useEffect(() => {
    if (!section) return;
    let outlined: Element | null = null;
    // The visitor scrolled or pressed something: the page is theirs, and is not moved again.
    let theirs = false;
    const taken = () => {
      theirs = true;
    };
    const show = () => {
      if (!theirs && outlined?.isConnected) outlined.scrollIntoView?.({ block: 'start' });
    };
    const outline = () => {
      if (outlined?.isConnected) return;
      outlined = partOf(section);
      outlined?.setAttribute('data-tour-stop', '');
      show();
    };
    outline();
    const observer = new MutationObserver(outline);
    observer.observe(document.body, { childList: true, subtree: true });
    // Again while the screen settles: the router puts a new page at its top once it is drawn, and the parts above
    // this one grow as their data arrives.
    const timers = settleAfterMs.map((ms) => window.setTimeout(show, ms));
    const moves = ['wheel', 'touchmove', 'keydown', 'pointerdown'] as const;
    for (const move of moves) window.addEventListener(move, taken, { passive: true });
    return () => {
      observer.disconnect();
      for (const timer of timers) window.clearTimeout(timer);
      for (const move of moves) window.removeEventListener(move, taken);
      outlined?.removeAttribute('data-tour-stop');
    };
  }, [section]);
}

export function TourGuide({ user }: { user: CurrentUser }) {
  return user.isDemoUser ? <VisitorsTour /> : null;
}

function VisitorsTour() {
  const router = useRouter();
  // Followed whether or not the visitor is walking the tour: beginning it opens a screen before the bar is drawn.
  useEffect(() => followAddress(router), [router]);
  const tour = useTour();
  return tour.progress.status === 'on' ? <TourBar tour={tour} /> : null;
}

function TourBar({ tour }: { tour: ReturnType<typeof useTour> }) {
  const { stop, number, total } = tour;
  // Hidden at one stop only: the words show again at the next, which is what the tour is for.
  const [hiddenAt, setHiddenAt] = useState<string | null>(null);
  const wordsShown = hiddenAt !== stop.id;
  const onScreen = useOnScreen(stop.screen);
  useStopOutline(onScreen ? stop.section : undefined);
  const bar = useRef<HTMLElement>(null);
  // The words float over the page's corner, outside the action slot's height, so the page's scroll padding does not
  // know them: once the visitor's focus goes to something on the page, they are put away, and nothing in focus is
  // beneath them (roadmap 1.23, rule R6). The button in the bar brings them back.
  useEffect(() => {
    if (!wordsShown) return;
    const onFocus = (event: FocusEvent) => {
      const target = event.target as Element | null;
      if (!target?.closest('main') || bar.current?.contains(target) || target.matches('[data-page-heading]')) return;
      setHiddenAt(stop.id);
    };
    document.addEventListener('focusin', onFocus);
    return () => document.removeEventListener('focusin', onFocus);
  }, [wordsShown, stop.id]);
  const last = number === total;
  return (
    <StickyActions>
      <section ref={bar} className={styles.bar} aria-labelledby={headingId} data-testid="demo-tour">
        {wordsShown && (
          <div className={styles.words}>
            <p id={wordsId} className={styles.text}>
              {stop.text}
            </p>
            <Button variant="quiet" onPress={() => setHiddenAt(stop.id)}>
              Got it
            </Button>
          </div>
        )}
        <h2
          id={headingId}
          ref={setBarHeading}
          tabIndex={-1}
          className={styles.stop}
          aria-describedby={wordsShown ? wordsId : undefined}
        >
          <span className={styles.count}>
            Tour {number} of {total}
          </span>{' '}
          {stop.title}
        </h2>
        <div className={styles.buttons}>
          {!onScreen && (
            <Button variant="secondary" onPress={() => void tour.goTo(tour.progress.stop)}>
              Show this stop
            </Button>
          )}
          {!wordsShown && (
            <Button variant="quiet" aria-label="What am I looking at?" onPress={() => setHiddenAt(null)}>
              <CircleHelp aria-hidden="true" />
            </Button>
          )}
          <Button variant="quiet" aria-label="Leave the tour" onPress={tour.leave}>
            <X aria-hidden="true" />
          </Button>
          <Button variant="secondary" aria-label="Back" isDisabled={number === 1} onPress={() => void tour.step(-1)}>
            <ChevronLeft aria-hidden="true" />
            <span className={styles.wide}>Back</span>
          </Button>
          <Button variant="primary" onPress={() => void tour.step(1)}>
            {last ? 'Finish' : 'Next'}
            {!last && <ChevronRight aria-hidden="true" />}
          </Button>
        </div>
      </section>
    </StickyActions>
  );
}
