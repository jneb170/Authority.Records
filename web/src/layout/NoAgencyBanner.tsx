// The banner under the header for a session that works in no agency (layout/noAgency.ts): the classic layout's agency
// banner, its message and when it shows. Not dismissible, as the classic one was not: it says why the menu is short.
import { AlertTriangle } from 'lucide-react';
import type { CurrentUser } from '../auth/session';
import { noAgencyMessage } from './noAgency';
import styles from './NoAgencyBanner.module.css';

export function NoAgencyBanner({ user }: { user: CurrentUser }) {
  const message = noAgencyMessage(user);
  if (!message) return null;
  return (
    <div className={styles.banner} role="status" data-testid="no-agency-banner">
      <AlertTriangle aria-hidden="true" className={styles.icon} />
      <p className={styles.text}>{message}</p>
    </div>
  );
}
