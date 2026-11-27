// A case's status as text on a tinted pill, as the classic CaseStatusBadge: the text carries the meaning ("Pending:
// lab"), the colour only repeats it. The tints are the record statuses' tokens, which the contrast test covers.
import { statusLabel } from './caseCodes';
import styles from './CaseStatusBadge.module.css';

const tone: Record<string, string | undefined> = {
  Unassigned: styles.unassigned,
  Active: styles.active,
  PendingLab: styles.pending,
  PendingWarrant: styles.pending,
  PendingProsecution: styles.pending,
  Suspended: styles.suspended,
  Closed: styles.closed,
};

export function CaseStatusBadge({ status }: { status: string }) {
  return <span className={`${styles.badge} ${tone[status] ?? styles.pending}`}>{statusLabel(status)}</span>;
}
