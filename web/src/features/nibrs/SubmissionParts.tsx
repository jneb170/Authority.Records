// What the submissions screens share: a submission's status and an item's outcome as text on a tinted pill (the colour
// only repeats the words), and a submission's counts in a line.
import type { NibrsSubmissionOutcome, NibrsSubmissionStatus, NibrsSubmissionSummary } from './api';
import { outcomeLabels, submissionStatusLabels, submissionStatusTone } from './labels';
import styles from './nibrs.module.css';

export function SubmissionStatusBadge({ status }: { status: NibrsSubmissionStatus }) {
  return (
    <span className={`${styles.badge} ${styles[submissionStatusTone[status]]}`}>
      {submissionStatusLabels[status] ?? status}
    </span>
  );
}

const outcomeTone: Record<NibrsSubmissionOutcome, string> = {
  None: 'archived',
  Pending: 'open',
  Accepted: 'closed',
  AcceptedWithWarnings: 'closed',
  Rejected: 'voided',
  Withdrawn: 'archived',
  Resolved: 'draft',
};

export function OutcomeBadge({ outcome }: { outcome: NibrsSubmissionOutcome }) {
  return <span className={`${styles.badge} ${styles[outcomeTone[outcome]]}`}>{outcomeLabels[outcome] ?? outcome}</span>;
}

const plural = (n: number, one: string, many: string) => `${n.toLocaleString()} ${n === 1 ? one : many}`;

/** "14 new, 2 replacements, 1 delete, 3 held": what the file carries, then, once sent, what the state said. */
export function submissionCounts(s: NibrsSubmissionSummary): string {
  const parts = [
    plural(s.newReportCount, 'new', 'new'),
    plural(s.replacementCount, 'replacement', 'replacements'),
    plural(s.deleteCount, 'delete', 'deletes'),
    plural(s.heldCount, 'held', 'held'),
  ];
  if (s.status === 'Sent' || s.status === 'Closed')
    parts.push(
      plural(s.acceptedCount + s.acceptedWithWarningsCount, 'accepted', 'accepted'),
      plural(s.rejectedCount, 'rejected', 'rejected'),
      plural(s.pendingCount, 'awaiting the state', 'awaiting the state'),
    );
  return parts.join(', ');
}
