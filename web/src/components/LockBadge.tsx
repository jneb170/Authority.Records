import { Lock } from 'lucide-react';
import styles from './LockBadge.module.css';

/** Who holds a record's edit lock. Says "you" when it is the signed-in user; just "Locked" when the name is unknown. */
export function LockBadge({ holder, isYou = false }: { holder?: string | undefined; isYou?: boolean }) {
  return (
    <span className={styles.badge}>
      <Lock aria-hidden="true" />
      <span>{isYou ? 'Locked by you' : holder ? `Locked · ${holder}` : 'Locked'}</span>
    </span>
  );
}
