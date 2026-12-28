import styles from './StatusBadge.module.css';

const known = ['Draft', 'Open', 'Closed', 'Archived', 'Voided'] as const;

/** A record's lifecycle status as text on a tinted pill. The text carries the meaning; the colour only repeats it. */
export function StatusBadge({
  status,
  looksLike = status,
}: {
  status: string;
  /** The status whose colour it takes, for a document with states of its own (an affidavit's "Sworn"). */
  looksLike?: string;
}) {
  const kind = (known as readonly string[]).includes(looksLike) ? looksLike.toLowerCase() : 'draft';
  return <span className={`${styles.badge} ${styles[kind]}`}>{status}</span>;
}
