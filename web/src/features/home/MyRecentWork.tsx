// "My recent work" on the home page (roadmap 2.2, Documents/specs/web-home.md): the signed-in user's drafts, the reports
// returned to them, and the other records they created or last changed, each row a link to its record. One read,
// GET /api/v1/me/recent-work, which lists only the user's own work (never a colleague's, never the agency's latest in its
// place) and is audited as naming exactly the rows it returns, which are the rows shown here.
import { useQuery } from '@tanstack/react-query';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { myRecentWorkQuery, type MyWorkItem } from './api';
import { activityLabel, recordHref, recordTypeLabel, reviewLabel } from './recentWork';
import styles from './home.module.css';

export function MyRecentWork({
  timeZone,
  clock,
  showsDrafts,
}: {
  timeZone: string | undefined;
  clock: string | undefined;
  /** Whether the user reads a type that has drafts (incidents, arrests, citations); names have none. */
  showsDrafts: boolean;
}) {
  const work = useQuery(myRecentWorkQuery);
  if (!work.data && !work.error) return null;

  const when = (utc: string) => (timeZone ? formatInstant(utcInstant(utc), timeZone, clock ?? '24h') : '');
  const columns: DataColumn<MyWorkItem>[] = [
    { id: 'record', header: 'Record', isRowHeader: true, phone: 'title', cell: (i) => i.identifier },
    { id: 'type', header: 'Type', width: 7, cell: (i) => recordTypeLabel(i.recordType) },
    { id: 'status', header: 'Status', phone: 'badge', cell: (i) => <StatusCell item={i} /> },
    { id: 'description', header: 'Description', width: 14, cell: (i) => i.description?.trim() || '—' },
    {
      id: 'last',
      header: 'Your last action',
      width: 14,
      cell: (i) => [activityLabel(i.activity), when(i.activityAtUtc)].filter(Boolean).join(' '),
    },
  ];

  const drafts = work.data?.drafts ?? [];
  const recent = work.data?.recent ?? [];
  const draftCount = work.data?.draftCount ?? 0;
  const nothing = work.data !== undefined && drafts.length === 0 && recent.length === 0;
  return (
    <section className={nothing ? styles.sectionFolded : styles.section} aria-labelledby="home-my-work-title">
      <div className={styles.sectionHeader}>
        <span className={styles.kicker}>My work</span>
        <h2 id="home-my-work-title" className={styles.sectionTitle}>
          My recent work
        </h2>
      </div>
      {work.error ? <ProblemMessage error={work.error} action="Could not load your recent work" /> : null}
      {nothing && (
        <p className={styles.muted}>
          Nothing yet. The drafts you start, the reports returned to you and the records you create or change will be
          listed here.
        </p>
      )}
      {work.data && !nothing && (
        <>
          {showsDrafts && (
            <div className={styles.queue}>
              <h3 className={styles.queueTitle}>
                My drafts <span className={styles.badge}>{draftCount}</span>
              </h3>
              {draftCount > drafts.length && (
                <p className={styles.muted}>
                  The first {drafts.length} of your {draftCount} drafts.
                </p>
              )}
              <DataTable
                label="My drafts"
                columns={columns}
                rows={drafts}
                rowKey={(i) => `${i.recordType}:${i.recordId}`}
                rowHref={recordHref}
                empty="No drafts: everything you started is finished."
              />
            </div>
          )}
          <div className={styles.queue}>
            <h3 className={styles.queueTitle}>Recently created or changed</h3>
            <DataTable
              label="Records I recently created or changed"
              columns={columns}
              rows={recent}
              rowKey={(i) => `${i.recordType}:${i.recordId}`}
              rowHref={recordHref}
              empty="No other records you created or changed."
            />
          </div>
        </>
      )}
    </section>
  );
}

/** The record's status as a badge (a name has none), and a report's review where it waits on someone, in words. */
function StatusCell({ item }: { item: MyWorkItem }) {
  const review = reviewLabel(item.review);
  if (!item.status && !review) return <>—</>;
  return (
    <span className={styles.statusCell}>
      {item.status && <StatusBadge status={item.status} />}
      {review && <span>{review}</span>}
    </span>
  );
}
