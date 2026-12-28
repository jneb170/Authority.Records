// How an organization's contact rows read (roadmap 1.13 PR 5b): the dates a part was held and the review state (D13),
// shared by the organization's people, the person's organizations and the location's "Organizations here".
import { calendarDate, formatDate } from '../nameDisplay';
import styles from './organizations.module.css';

/** The dates a row held its part, in words. */
export function heldText(fromDate: string | null | undefined, toDate: string | null | undefined) {
  const from = formatDate(calendarDate(fromDate));
  const to = formatDate(calendarDate(toDate));
  if (from && to) return `${from} to ${to}`;
  if (from) return `Since ${from}`;
  if (to) return `Until ${to}`;
  return 'Not recorded';
}

/** A contact's review, in words (D13): due is never hidden, since a stale key holder is still the best lead. */
export function ReviewState({
  reviewedOn,
  dueForReviewSince,
}: {
  reviewedOn: string | null | undefined;
  dueForReviewSince: string | null | undefined;
}) {
  const reviewed = formatDate(calendarDate(reviewedOn));
  const due = formatDate(calendarDate(dueForReviewSince));
  return (
    <span className={styles.reviewState}>
      {due && <span className={styles.due}>Due for review since {due}</span>}
      <span>{reviewed ? `Reviewed ${reviewed}` : 'Never reviewed'}</span>
    </span>
  );
}
