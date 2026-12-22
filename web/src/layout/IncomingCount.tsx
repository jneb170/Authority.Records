// How many suggestions of other systems wait for the user, beside "Incoming review" in the menu (roadmap 1G.0 PR 8). Read
// when the app opens, when the user moves to another page or comes back to the window after a minute or more, and after an
// answer: never on a timer (the screens do not poll for an idle user). A count that could not be read shows nothing: the
// queue itself says what is wrong.
import { useEffect, useRef } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useRouterState } from '@tanstack/react-router';
import { AlertTriangle } from 'lucide-react';
import { incomingCountsQuery } from '../api/incoming';
import styles from './IncomingCount.module.css';

export function IncomingCount() {
  const queryClient = useQueryClient();
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  const { data } = useQuery(incomingCountsQuery);
  const last = useRef(pathname);
  useEffect(() => {
    if (last.current === pathname) return;
    last.current = pathname;
    void queryClient.fetchQuery(incomingCountsQuery).catch(() => undefined);
  }, [pathname, queryClient]);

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
