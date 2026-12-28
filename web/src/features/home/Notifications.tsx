// "Notifications" on home (roadmap 4.4): what others did to the reader's work, the latest first, each a link to its record. Opening
// one clears it, and so does its own button; what is still to be done stands under "Waiting for you" until it is done.
import { Fragment, useRef, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Briefcase, CircleCheck, CircleHelp, ClipboardList, OctagonPause, RefreshCw, Undo2, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatClockTime, toLocalInput, utcInstant } from '../../time/zonedTime';
import { useAnnouncement } from '../arrests/useAnnouncement';
import { recordRoute } from '../pins/api';
import { recentWhen } from '../recent/recentList';
import { noticePieces, noticeText } from './notices';
import {
  askNoticesAgain,
  clearNotice,
  clearNotices,
  forgetNotice,
  noticesQuery,
  restoreNotice,
  type Notice,
  type Notices,
} from './noticesApi';
import home from './home.module.css';
import styles from './notifications.module.css';

/** How many show before "Show all": the box stays small. */
const shown = 4;

const icons: Record<string, ReactNode> = {
  Returned: <Undo2 aria-hidden="true" />,
  SupplementReturned: <Undo2 aria-hidden="true" />,
  CaseRequestReturned: <Undo2 aria-hidden="true" />,
  ReopenDeclined: <Undo2 aria-hidden="true" />,
  BackForReview: <RefreshCw aria-hidden="true" />,
  SupplementBackForReview: <RefreshCw aria-hidden="true" />,
  Approved: <CircleCheck aria-hidden="true" />,
  SupplementApproved: <CircleCheck aria-hidden="true" />,
  ReopenApproved: <CircleCheck aria-hidden="true" />,
  CaseRequestApproved: <CircleCheck aria-hidden="true" />,
  TaskDone: <CircleCheck aria-hidden="true" />,
  CaseAssigned: <Briefcase aria-hidden="true" />,
  TaskAssigned: <ClipboardList aria-hidden="true" />,
  AcceptanceStopped: <OctagonPause aria-hidden="true" />,
};

const clearing = ['me', 'notices', 'clear'] as const;

/** For a reader of records: its request asks records.read. */
export function Notifications() {
  const queryClient = useQueryClient();
  const [all, setAll] = useState(false);
  // Every one is asked for once "Show all" is pressed, and the few stay on the screen until it is answered, or if it is refused.
  const [allAsked, setAllAsked] = useState(false);
  const every = useQuery({ ...noticesQuery(), enabled: allAsked, gcTime: 0 });
  const few = useQuery({ ...noticesQuery(shown), enabled: !every.data });
  const list = every.data ? every : few;
  const { data: settings } = useAgencySettings();
  const [announcement, say] = useAnnouncement();
  const title = useRef<HTMLHeadingElement>(null);
  const rows = useRef<HTMLUListElement>(null);

  // Of several quick presses any can be refused: kept here, for a mutation knows only its last one. The next press is a new try.
  const [refusal, setRefusal] = useState<unknown>();

  const clear = useMutation({
    mutationKey: clearing,
    mutationFn: clearNotice,
    onMutate: (notice: Notice) => forgetNotice(queryClient, notice),
    onError: (error, notice) => {
      setRefusal(error);
      restoreNotice(queryClient, notice);
    },
    onSettled: (_, error) => {
      // Not while another is on its way: the answer would still have that one.
      if (queryClient.isMutating({ mutationKey: clearing }) > 1) return;
      const held = queryClient.getQueryData<Notices>(noticesQuery(every.data ? undefined : shown).queryKey);
      if (error || !held || held.items.length < held.totalCount) return askNoticesAgain(queryClient);
    },
  });
  const clearAll = useMutation({
    mutationKey: clearing,
    mutationFn: clearNotices,
    onSuccess: () => {
      title.current?.focus();
      say('Notifications cleared.');
    },
    onError: setRefusal,
    onSettled: () => askNoticesAgain(queryClient),
  });

  if (!settings || (!list.data && !list.error)) return null;
  const open = all && !!every.data;
  const items = (list.data?.items ?? []).slice(0, open ? undefined : shown);
  const total = list.data?.totalCount ?? 0;
  const { timeZoneId: timeZone, timeDisplayFormat: clock } = settings;
  // The day the list was read.
  const today = toLocalInput(list.dataUpdatedAt, timeZone).slice(0, 10);
  // The time for one from today, with its zone, and the date for an older one.
  const when = (notice: Notice) => {
    const at = utcInstant(notice.happenedAtUtc);
    return toLocalInput(at, timeZone).slice(0, 10) === today
      ? formatClockTime(at, timeZone, clock)
      : recentWhen({ lastAtUtc: notice.happenedAtUtc }, { timeZone, clock });
  };

  const onMore = () => {
    setAll(!open);
    setAllAsked(true);
    // Refused before: asked once more.
    if (every.error) void every.refetch();
  };
  const onClear = (notice: Notice, at: number) => {
    // The row goes, and its button with it: the keyboard goes on to the next one's, so several are cleared in a row.
    const buttons = rows.current?.querySelectorAll<HTMLElement>('[data-clear-notice]') ?? [];
    (buttons[at + 1] ?? buttons[at - 1] ?? title.current)?.focus();
    say('Cleared.');
    setRefusal(undefined);
    clear.mutate(notice);
  };

  return (
    <section className={styles.box} aria-labelledby="home-notices-title">
      <div className={styles.head}>
        <h2 id="home-notices-title" ref={title} tabIndex={-1} className={styles.title}>
          Notifications
        </h2>
        {total > 0 && <span className={home.badge}>{total}</span>}
        {list.data && total === 0 && <p className={styles.note}>Nothing new.</p>}
        {total > 1 && (
          <Button
            variant="quiet"
            className={styles.action ?? ''}
            // Not disabled: the keyboard is on it, and stays there if the server refuses.
            isPending={clearAll.isPending}
            onPress={() => {
              setRefusal(undefined);
              if (items[0]) clearAll.mutate(items[0]);
            }}
          >
            Clear all
          </Button>
        )}
      </div>
      {(list.error ?? every.error) && (
        <ProblemMessage error={list.error ?? every.error} action="Could not load your notifications" />
      )}
      {refusal !== undefined && <ProblemMessage error={refusal} action="Could not clear the notification" />}
      {items.length > 0 && (
        <ul ref={rows} className={styles.rows}>
          {items.map((notice, i) => (
            <li key={notice.id} className={styles.row}>
              <span className={styles.icon}>{icons[notice.kind] ?? <CircleHelp aria-hidden="true" />}</span>
              <Link to={recordRoute(notice)} className={styles.text} onClick={() => clear.mutate(notice)}>
                <span className={styles.sentence}>
                  {noticePieces(notice, today).map((piece, n) => (
                    <Fragment key={n}>
                      {n > 0 && ' '}
                      {piece.value ? <span className={styles.value}>{piece.text}</span> : piece.text}
                    </Fragment>
                  ))}
                </span>{' '}
                <span className={styles.when}>{when(notice)}</span>
              </Link>
              <Button
                variant="quiet"
                className={styles.clear ?? ''}
                data-clear-notice=""
                aria-label={`Clear: ${noticeText(notice, today)}`}
                onPress={() => onClear(notice, i)}
              >
                <X aria-hidden="true" />
              </Button>
            </li>
          ))}
        </ul>
      )}
      {items.length > 0 && total > shown && (
        <Button variant="quiet" className={styles.more ?? ''} onPress={onMore}>
          {open ? 'Show fewer' : `Show all ${total}`}
        </Button>
      )}
      <span role="status" className="sr-only">
        {announcement}
      </span>
    </section>
  );
}
