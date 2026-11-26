import { Lock } from 'lucide-react';
import styles from './LockBadge.module.css';

/** Who holds a record's edit lock. Says "you" when it is the signed-in user. */
export function LockBadge({ holder, isYou = false }: { holder: string; isYou?: boolean }) {
  return (
    <span className={styles.badge}>
      <Lock aria-hidden="true" />
      <span>{isYou ? 'Locked by you' : `Locked · ${holder}`}</span>
    </span>
  );
}
