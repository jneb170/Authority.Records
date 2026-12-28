// "My open locks" on the home page, beside the drafts and recent work (roadmap 2.2, the last part of "My work"): the
// records the signed-in user is editing now (GET /api/v1/me/locks, their own locks in their agency only), each with when
// the lock was last renewed (taken, or renewed by working on the record), a link to open the record (where it has a React screen) and Release, which sends the record's own release route: the server
// checks the lock is theirs. A lock someone took over or that lapsed is simply gone from the next read.
import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-aria-components';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { myLocksQuery, releaseMyLock, type MyLock } from './api';
import { hasRecordScreen, recordHref, recordTypeLabel } from './recentWork';
import styles from './locks.module.css';
import home from './home.module.css';

export function MyLocks({ timeZone, clock }: { timeZone: string | undefined; clock: string | undefined }) {
  const locks = useQuery(myLocksQuery);
  const [released, setReleased] = useState(false);
  const outcome = useRef<HTMLParagraphElement>(null);
  const rows = locks.data?.locks ?? [];
  // The last lock let go here takes its row, and the pressed button, with it: the section stays to say so, and holds the focus.
  const allReleased = released && locks.data !== undefined && rows.length === 0;
  useEffect(() => {
    if (allReleased) outcome.current?.focus();
  }, [allReleased]);
  if (!locks.data && !locks.error) return null;
  const when = (utc: string) => (timeZone ? formatInstant(utcInstant(utc), timeZone, clock ?? '24h') : '');
  // No lock held: no room taken.
  if (locks.data && rows.length === 0 && !allReleased) return null;
  return (
    <section className={home.section} aria-labelledby="home-my-locks-title">
      <div className={home.sectionHeader}>
        <span className={home.kicker}>My work</span>
        <h2 id="home-my-locks-title" className={home.sectionTitle}>
          My open locks
        </h2>
      </div>
      {locks.error && <ProblemMessage error={locks.error} action="Could not load your open locks" />}
      {rows.length > 0 && (
        <ul className={styles.list} aria-label="My open locks">
          {rows.map((lock) => (
            <LockRow
              key={`${lock.recordType}:${lock.recordId}`}
              lock={lock}
              when={when}
              onRelease={() => setReleased(true)}
              // Others are still held: one that lapses later is not a release, and must not take the focus.
              onSettled={(left) => setReleased(left === 0)}
            />
          ))}
        </ul>
      )}
      {allReleased && (
        <p ref={outcome} tabIndex={-1} className={home.muted}>
          No open locks.
        </p>
      )}
    </section>
  );
}

function LockRow({
  lock,
  when,
  onRelease,
  onSettled,
}: {
  lock: MyLock;
  when: (utc: string) => string;
  onRelease: () => void;
  /** The release is answered and the list read again: how many locks are left. */
  onSettled: (left: number) => void;
}) {
  const queryClient = useQueryClient();
  const release = useMutation({
    mutationFn: () => releaseMyLock(lock),
    // Whatever the answer, read the list again: a refused release is often a lock that lapsed or was taken over.
    onSettled: async () => {
      await queryClient.invalidateQueries({ queryKey: myLocksQuery.queryKey });
      onSettled(queryClient.getQueryData(myLocksQuery.queryKey)?.locks.length ?? 0);
    },
  });
  const taken = when(lock.lockedAtUtc);
  const lapses = when(lock.expiresAtUtc);
  const label = `${recordTypeLabel(lock.recordType)} ${lock.identifier}`;
  return (
    <li className={styles.item}>
      <span className={styles.type}>{recordTypeLabel(lock.recordType)}</span>
      {hasRecordScreen(lock.recordType) ? (
        <Link href={recordHref(lock)}>{lock.identifier}</Link>
      ) : (
        <span>{lock.identifier}</span>
      )}
      <span className={styles.when}>
        {[taken && `Last active ${taken}`, lapses && `lapses ${lapses} unless you keep working`]
          .filter(Boolean)
          .join(', ')}
      </span>
      <Button
        variant="secondary"
        onPress={() => {
          onRelease();
          release.mutate();
        }}
        isDisabled={release.isPending}
        aria-label={`Release lock on ${label}`}
      >
        Release
      </Button>
      {release.error && (
        <div className={styles.problem}>
          <ProblemMessage error={release.error} action={`Could not release the lock on ${label}`} />
        </div>
      )}
    </li>
  );
}
