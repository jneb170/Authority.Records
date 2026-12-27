// "Start here" (demo only): the panel at the top of Home that begins the guided tour, or picks it up where the
// visitor left it. Anyone but a demo visitor gets nothing: the tour follows records only the demo's seed holds.
import { Compass } from 'lucide-react';
import { useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { stops } from './stops';
import { useTour } from './useTour';
import styles from './tour.module.css';

const headingId = 'demo-tour-start';

export function TourStartPanel() {
  return useCurrentUser().isDemoUser ? <StartPanel /> : null;
}

function StartPanel() {
  const tour = useTour();
  const { status } = tour.progress;

  // Not now, or finished: one line, so the page's own work comes first, with the way back in.
  if (status === 'dismissed' || status === 'done') {
    return (
      <section className={`${styles.panel} ${styles.line}`} aria-labelledby={headingId} data-testid="demo-tour-start">
        <div className={styles.panelWords}>
          <h2 id={headingId} className={styles.panelTitle}>
            {status === 'done' ? 'You finished the guided tour.' : 'New here? A guided tour follows one burglary.'}
          </h2>
        </div>
        <div className={styles.panelButtons}>
          <Button variant="secondary" onPress={() => void tour.begin()}>
            {status === 'done' ? 'Take it again' : 'Start the tour'}
          </Button>
        </div>
      </section>
    );
  }

  const begun = status !== 'new';
  return (
    <section className={styles.panel} aria-labelledby={headingId} data-testid="demo-tour-start">
      <div className={styles.panelWords}>
        <h2 id={headingId} className={styles.panelTitle}>
          Start here
        </h2>
        <p className={styles.panelText}>
          Follow one burglary from the dispatch call to the prosecutor: {stops.length} short stops on the real screens,
          about five minutes. Leave at any stop and pick it up later.
        </p>
        <p className={styles.route}>
          {begun
            ? `You are at stop ${tour.number} of ${tour.total}: ${tour.stop.title}`
            : stops.map((stop) => stop.title).join(' · ')}
        </p>
      </div>
      <div className={styles.panelButtons}>
        {begun ? (
          <>
            <Button variant="quiet" onPress={() => void tour.begin()}>
              Start over
            </Button>
            <Button variant="primary" onPress={() => void tour.goTo(tour.progress.stop)}>
              <Compass aria-hidden="true" />
              Continue the tour
            </Button>
          </>
        ) : (
          <>
            <Button variant="quiet" onPress={tour.dismiss}>
              Not now
            </Button>
            <Button variant="primary" onPress={() => void tour.begin()}>
              <Compass aria-hidden="true" />
              Start the tour
            </Button>
          </>
        )}
      </div>
    </section>
  );
}
