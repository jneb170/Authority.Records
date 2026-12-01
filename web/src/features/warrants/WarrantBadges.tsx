// A warrant's status, attention flags and cautions as text on tinted pills. The text carries the meaning; the colour
// only repeats it (WCAG 1.4.1).
import { alertCodes, attentionLabel, statusLabel, statusTone, type WarrantStatus } from './labels';
import styles from './warrants.module.css';

export function WarrantStatusBadge({ status }: { status: WarrantStatus }) {
  return <span className={`${styles.badge} ${styles[statusTone(status)]}`}>{statusLabel(status)}</span>;
}

/** The server's attention codes, the most urgent first, as it orders them; "do not act" flags in the alert style. */
export function AttentionBadges({ codes }: { codes: readonly string[] }) {
  if (codes.length === 0) return null;
  return (
    <span className={styles.badges}>
      {codes.map((c) => (
        <span key={c} className={`${styles.badge} ${alertCodes.has(c) ? styles.alertBadge : styles.flagBadge}`}>
          {attentionLabel(c)}
        </span>
      ))}
    </span>
  );
}

/** Cautions as short badges (the list's column, D12). */
export function CautionBadges({ cautions }: { cautions: readonly string[] }) {
  if (cautions.length === 0) return null;
  return (
    <span className={styles.badges}>
      {cautions.map((c) => (
        <span key={c} className={`${styles.badge} ${styles.alertBadge}`}>
          {c}
        </span>
      ))}
    </span>
  );
}
