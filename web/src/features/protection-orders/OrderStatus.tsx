// An order's status as text on a tinted pill: in force, not yet in effect, or ended, with "expiring soon" spelled out.
// The text carries the meaning; the colour only repeats it (WCAG 1.4.1).
import { statusLabel, statusTone, type OrderStatus as Status } from './labels';
import styles from './protectionOrders.module.css';

export function OrderStatus({
  status,
  inForce,
  expiringSoon,
}: {
  status: Status;
  inForce: boolean;
  expiringSoon: boolean;
}) {
  return (
    <span className={`${styles.badge} ${styles[statusTone(status, inForce)]}`}>
      {statusLabel(status)}
      {expiringSoon && ', expiring soon'}
    </span>
  );
}
