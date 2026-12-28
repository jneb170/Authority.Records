// "Pinned records" on the home page, beside "My recent work" (roadmap 5.5): the records the user pinned from their pages,
// newest pin first, each a link to its page. The server lists only the ones the user may see now; one that was deleted,
// restricted or put out of their reach is not here and nothing says why, so this block never explains an absence.
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-aria-components';
import { ProblemMessage } from '../../components/ProblemMessage';
import { myPinsQuery, pinnedRecordHref, pinnedTypeLabel, statusText } from './api';
import styles from '../home/home.module.css';
import pins from './pins.module.css';

export function PinnedRecords() {
  const list = useQuery(myPinsQuery);
  if (!list.data && !list.error) return null;
  const items = list.data?.items ?? [];
  // With nothing pinned the section takes no room: Pin, on a record's page, says what it does.
  if (list.data !== undefined && items.length === 0) return null;
  return (
    <section className={styles.section} aria-labelledby="home-pinned-title">
      <div className={styles.sectionHeader}>
        <span className={styles.kicker}>Pinned</span>
        <h2 id="home-pinned-title" className={styles.sectionTitle}>
          Pinned records
        </h2>
      </div>
      {list.error && <ProblemMessage error={list.error} action="Could not load your pinned records" />}
      {items.length > 0 && (
        <ul className={pins.list} aria-label="Pinned records">
          {items.map((item) => {
            const href = pinnedRecordHref(item);
            return (
              <li key={`${item.recordType}:${item.recordId}`} className={pins.item}>
                <span className={pins.type}>{pinnedTypeLabel(item.recordType)}</span>
                {href ? <Link href={href}>{item.identifier}</Link> : <span>{item.identifier}</span>}
                {item.status && <span className={pins.status}>{statusText(item.status)}</span>}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
