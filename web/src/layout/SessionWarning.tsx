// The session's warnings under the header (roadmap 1.5 PR 3b, D5; fixed, not settings): two minutes before the idle
// lock, with "Stay signed in" (the press is activity), and 15 and 5 minutes before the absolute limit, which no activity
// extends (owner decision 2). auth/sessionLock.ts decides when each is due. Each region stays in the page, so each
// warning is announced once, when its text comes; a warning's text does not change while it is shown.
import { Clock, TimerReset } from 'lucide-react';
import { useAgencySettings } from '../api/agency';
import { staySignedIn, useSessionLock } from '../auth/sessionLock';
import { Button } from '../components/Button';
import { formatClockTime, utcInstant } from '../time/zonedTime';
import styles from './SessionWarning.module.css';

const minutes = (n: number) => `${n} minute${n === 1 ? '' : 's'}`;

export function SessionWarning() {
  const { lockWarningMinutes, endWarning } = useSessionLock();
  const { data: settings } = useAgencySettings();
  const endsAt =
    endWarning &&
    formatClockTime(
      utcInstant(endWarning.endsAtUtc),
      settings?.timeZoneId ?? 'UTC',
      settings?.timeDisplayFormat ?? '24h',
    );
  return (
    <>
      <div role="status">
        {lockWarningMinutes !== undefined && (
          <div className={styles.warning} data-testid="session-lock-warning">
            <TimerReset aria-hidden="true" className={styles.icon} />
            <p className={styles.text}>Your session will lock in {minutes(lockWarningMinutes)}.</p>
            <Button variant="secondary" onPress={staySignedIn}>
              Stay signed in
            </Button>
          </div>
        )}
      </div>
      <div role="status">
        {endWarning && (
          <div className={styles.warning} data-testid="session-end-warning">
            <Clock aria-hidden="true" className={styles.icon} />
            <p className={styles.text}>
              Your session ends at <time dateTime={endWarning.endsAtUtc}>{endsAt}</time>, in{' '}
              {minutes(endWarning.minutes)}. Save your work.
            </p>
          </div>
        )}
      </div>
    </>
  );
}
