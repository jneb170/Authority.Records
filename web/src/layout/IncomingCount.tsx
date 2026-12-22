// How many suggestions of other systems wait for the user, beside "Incoming review" in the menu (roadmap 1G.0 PR 8). Read
// again after an answer, and as `useReadOnPage` says. A count that could not be read shows nothing: the queue itself says
// what is wrong.
import { AlertTriangle } from 'lucide-react';
import { incomingCountsQuery } from '../api/incoming';
import { useReadOnPage } from './useReadOnPage';
import styles from './IncomingCount.module.css';

export function IncomingCount() {
  const data = useReadOnPage(incomingCountsQuery);

  if (!data || data.open === 0) return null;
  const { open, overdue } = data;
  return (
    <span className={`${styles.count} ${overdue > 0 ? styles.overdue : ''}`}>
      {overdue > 0 && <AlertTriangle aria-hidden="true" />}
      <span aria-hidden="true">{open > 999 ? '999+' : open}</span>
      <span className="sr-only">
        {' '}
        {open.toLocaleString('en-US')} waiting{overdue > 0 && `, ${overdue.toLocaleString('en-US')} too long`}
      </span>
    </span>
  );
}
