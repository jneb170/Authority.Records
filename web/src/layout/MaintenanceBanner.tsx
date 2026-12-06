// The maintenance banner (roadmap 2.9): shown under the header to everyone signed in until the maintenance time, and
// dismissible for the browser session.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Wrench, X } from 'lucide-react';
import { useAgencySettings } from '../api/agency';
import { Button } from '../components/Button';
import { formatInstant, utcInstant } from '../time/zonedTime';
import { dismiss, hasPassed, isDismissed, maintenanceNoticeQuery } from './maintenanceNotice';
import styles from './MaintenanceBanner.module.css';

export function MaintenanceBanner() {
  const { data: notice } = useQuery(maintenanceNoticeQuery);
  const [, rerender] = useState(0);
  const { data: settings } = useAgencySettings();
  // A notice whose time has passed is gone from the next read; this also hides it on the tab's next render.
  if (!notice || isDismissed(notice) || hasPassed(notice)) return null;
  const when = formatInstant(
    utcInstant(notice.atUtc),
    settings?.timeZoneId ?? 'UTC',
    settings?.timeDisplayFormat ?? '24h',
  );
  return (
    <div className={styles.banner} role="status" data-testid="maintenance-banner">
      <Wrench aria-hidden="true" className={styles.icon} />
      <p className={styles.text}>
        <strong>Maintenance.</strong> {notice.message} <time dateTime={notice.atUtc}>({when})</time>
      </p>
      <Button
        variant="quiet"
        aria-label="Dismiss the maintenance notice"
        onPress={() => {
          dismiss(notice);
          rerender((n) => n + 1);
        }}
      >
        <X aria-hidden="true" />
      </Button>
    </div>
  );
}
