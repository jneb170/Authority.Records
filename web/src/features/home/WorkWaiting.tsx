// "Waiting for you" (Documents/specs/web-home.md): a card per queue that holds something, each with its count and the
// one to take first (workCards.ts), for the kinds of work this person's page shows (layout.ts). Every read is one the
// person may already make, asked only where their permissions admit it and their page shows its kind of work: nobody is
// sent a refusal, and a queue that is not somebody's job is not read (or written to the audit log) until they ask for it.
// A review queue has no screen of its own: its card opens its list under the cards (HomeScreen.tsx), from the same read.
import { useState } from 'react';
import { BriefcaseBusiness, CircleCheck, ClipboardCheck } from 'lucide-react';
import { Button as AriaButton, Link } from 'react-aria-components';
import { useAgencySettings } from '../../api/agency';
import { incomingCountsQuery } from '../../api/incoming';
import { Permissions } from '../../auth/permissions';
import { ProblemMessage } from '../../components/ProblemMessage';
import { caseCountsQuery } from '../cases/api';
import {
  arrestsReturnedToMeQuery,
  awaitingArrestReviewQuery,
  awaitingReopenRequestsQuery,
  awaitingReviewQuery,
  awaitingSupplementReviewQuery,
  myRecentWorkQuery,
  returnedToMeQuery,
  supplementsToFinishQuery,
} from './api';
import { areaTitles, type WorkArea } from './layout';
import { useAsked } from './useAsked';
import { homeWork, type QueueKey, type WorkCard } from './workCards';
import {
  callsNeedingReportQuery,
  duplicateNamesQuery,
  fieldContactsToReviewQuery,
  nibrsRejectedQuery,
  nibrsToFixQuery,
  openReleaseRequestsQuery,
  reportsForRecordsQuery,
  sentBackByRecordsQuery,
} from './workQueries';
import styles from './home.module.css';

export interface WorkWaitingProps {
  can: (permission: string) => boolean;
  /** The kinds of other people's work this person's page shows (layout.ts). Their own always shows. */
  areas: readonly WorkArea[];
  /**
   * Whether the page shows the agency's calls that need a report to somebody who has none of their own: where writing a
   * report from a call is the person's job or their shift's (HomeScreen.tsx). Their own calls always show.
   */
  agencyCalls: boolean;
  /** Their own work is their page: it stands first, in cards, and any queues they asked to see come under it. */
  ownFirst: boolean;
  /** The lists open under the cards, and what a card's "Show all" does. */
  opened: ReadonlySet<QueueKey>;
  onToggle: (queues: QueueKey[]) => void;
}

export function WorkWaiting({ can, areas, agencyCalls: owedCalls, ownFirst, opened, onToggle }: WorkWaitingProps) {
  const incidents = can(Permissions.incidentRead);
  const review = areas.includes('review');
  const records = areas.includes('records');
  // The review queues and the user's own work, each under the rule its list asks it with (HomeScreen.tsx).
  const awaiting = useAsked(awaitingReviewQuery, review && incidents && can(Permissions.incidentApprove));
  const supplements = useAsked(awaitingSupplementReviewQuery, review && incidents && can(Permissions.incidentApprove));
  const arrests = useAsked(awaitingArrestReviewQuery, review && can(Permissions.arrestApprove));
  const reopenRequests = useAsked(awaitingReopenRequestsQuery, review && incidents && can(Permissions.incidentReopen));
  const returned = useAsked(returnedToMeQuery, incidents && can(Permissions.incidentWrite));
  const returnedArrests = useAsked(arrestsReturnedToMeQuery, can(Permissions.arrestWrite));
  const toFinish = useAsked(supplementsToFinishQuery, incidents && can(Permissions.recordsWrite));
  // Drafts are of incidents, arrests and citations: a reader of none has none ("My recent work" asks the same).
  const recentWork = useAsked(
    myRecentWorkQuery,
    [Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead].some(can),
  );
  // A case shows its incident: the server counts cases only for a reader of both.
  const cases = useAsked(caseCountsQuery, can(Permissions.caseRead) && incidents);

  // The menu's own count, which it reads for the same person (layout/IncomingCount.tsx).
  const incoming = useAsked(incomingCountsQuery, records && can(Permissions.interfaceReview));
  // The queue lists only reports of records the reader may open: with no record read it is always empty (the menu's rule).
  const nibrsReader =
    records &&
    can(Permissions.nibrsReport) &&
    [Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead].some(can);
  const nibrs = useAsked(nibrsToFixQuery, nibrsReader);
  const nibrsRejected = useAsked(nibrsRejectedQuery('Rejected'), nibrsReader);
  const nibrsRejectedAfter = useAsked(nibrsRejectedQuery('RejectedAfterAcceptance'), nibrsReader);
  const duplicates = useAsked(duplicateNamesQuery, records && can(Permissions.nameMerge));
  const release = useAsked(openReleaseRequestsQuery, records && can(Permissions.releaseRead));
  const fieldContacts = useAsked(fieldContactsToReviewQuery, review && can(Permissions.fieldContactReview));
  // Records' check after approval (post-MVP item 14): asked only while the agency has it on. Off means off.
  const settings = useAgencySettings();
  const recordsReview = incidents && settings.data?.recordsReviewOn === true;
  const recordsToCheck = useAsked(
    reportsForRecordsQuery,
    records && recordsReview && can(Permissions.incidentRecordsCheck),
  );
  // A report sent back waits for somebody who may change it or answer.
  const recordsSentBack = useAsked(sentBackByRecordsQuery, recordsReview && can(Permissions.incidentWrite));
  // A call that needs a report waits for somebody who may write one. The agency's are asked for only when the person
  // has none of their own, so someone new still sees what is owed, and only on a page whose job that is: a records
  // clerk or a detective may write a report, and the patrol shift's calls are still not theirs.
  const reportWriter = can(Permissions.callRead) && can(Permissions.incidentWrite);
  const myCalls = useAsked(callsNeedingReportQuery(true), reportWriter);
  const agencyCalls = useAsked(
    callsNeedingReportQuery(false),
    reportWriter && owedCalls && myCalls.data?.totalCount === 0,
  );

  const reads = [
    awaiting,
    supplements,
    arrests,
    reopenRequests,
    returned,
    returnedArrests,
    toFinish,
    recentWork,
    cases,
    incoming,
    nibrs,
    nibrsRejected,
    nibrsRejectedAfter,
    duplicates,
    release,
    fieldContacts,
    recordsToCheck,
    recordsSentBack,
    // Whether the two above are asked at all: until it is known, nothing says that nothing waits. The page's head says why
    // when it could not be read.
    ...(incidents && ((records && can(Permissions.incidentRecordsCheck)) || can(Permissions.incidentWrite))
      ? [settings]
      : []),
    myCalls,
    agencyCalls,
  ];
  // A read that is not asked for is neither loading nor failed (useAsked.ts); one the browser holds back while it is offline has not
  // answered either.
  const loading = reads.some((r) => r.isLoading || (r.isPending && r.isPaused));
  // Any read that failed: the page must not say that nothing waits when it could not look. The agency's settings say so
  // themselves in the page's head.
  const error = reads.find((r) => r !== settings && r.error)?.error;
  const unread = reads.some((r) => r.isError);

  const work = homeWork(
    {
      supervisor: areas.includes('cases') && can(Permissions.caseSupervise),
      awaiting: awaiting.data,
      supplements: supplements.data,
      arrests: arrests.data,
      reopenRequests: reopenRequests.data,
      returned: returned.data,
      returnedArrests: returnedArrests.data,
      toFinish: toFinish.data,
      recentWork: recentWork.data,
      cases: cases.data,
      incoming: incoming.data,
      nibrs: nibrs.data,
      nibrsRejected: nibrsRejected.data,
      nibrsRejectedAfter: nibrsRejectedAfter.data,
      duplicates: duplicates.data,
      release: release.data,
      fieldContacts: fieldContacts.data,
      recordsToCheck: recordsToCheck.data,
      recordsSentBack: recordsSentBack.data,
      myCalls: myCalls.data,
      agencyCalls: agencyCalls.data,
    },
    areas,
    ownFirst,
  );
  const something = work.groups.length > 0 || work.yours.length > 0;
  const toggle = { opened, onToggle };

  return (
    <section className={styles.section} aria-labelledby="home-waiting-title">
      <div className={styles.sectionHeader}>
        <h2 id="home-waiting-title" className={styles.sectionTitle}>
          Waiting for you
        </h2>
      </div>
      {error ? <ProblemMessage error={error} action="Could not load everything that is waiting" /> : null}
      {work.groups.map((g) => {
        // A heading over the cards only where the page has more than one kind of work: one kind needs no name.
        const title = work.groups.length < 2 ? undefined : g.group === 'yours' ? 'Your own work' : areaTitles[g.group];
        const titleId = `home-work-group-${g.group}`;
        return (
          <div key={g.group} className={styles.workGroup}>
            {title && (
              <p id={titleId} className={styles.workGroupTitle}>
                {title}
              </p>
            )}
            <ul className={styles.workCards} aria-labelledby={title ? titleId : 'home-waiting-title'}>
              {g.cards.map((card) => (
                <WorkCardItem key={card.key} card={card} {...toggle} />
              ))}
            </ul>
          </div>
        );
      })}
      {!something &&
        (loading ? (
          <p className={styles.muted} role="status">
            Checking what is waiting…
          </p>
        ) : (
          // After a failed read the message above stands alone: the page could not look.
          !error &&
          (unread ? (
            <p className={styles.muted}>Some of what may be waiting could not be loaded.</p>
          ) : (
            <p className={styles.allClear}>
              <CircleCheck aria-hidden="true" />
              Nothing is waiting for you.
            </p>
          ))
        ))}
      {something && areas.length > 0 && work.groups.every((g) => g.group === 'yours') && !loading && !unread && (
        <p className={styles.allClear}>
          <CircleCheck aria-hidden="true" />
          Nothing is waiting in your queues.
        </p>
      )}
      {work.yours.length > 0 && (
        <div className={styles.yours}>
          <p id="home-work-yours" className={styles.workGroupTitle}>
            Your own work
          </p>
          <ul className={styles.yoursList} aria-labelledby="home-work-yours">
            {work.yours.map((card) => (
              <li key={card.key}>
                <YoursItem card={card} {...toggle} />
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}

interface Toggle {
  opened: ReadonlySet<QueueKey>;
  onToggle: (queues: QueueKey[]) => void;
}

const isOpen = (queues: QueueKey[], opened: ReadonlySet<QueueKey>) => queues.every((q) => opened.has(q));

/**
 * The lists a card opens, where they hold more than the one it already names. A button once pressed stays, whatever is left
 * in the queue: it closes the list it opened, and keeps the focus when it does.
 */
function useLists(card: WorkCard, { opened, onToggle }: Toggle) {
  const [pressed, setPressed] = useState(false);
  const lists =
    card.opens && ((card.lists?.total ?? 0) > 1 || pressed || isOpen(card.opens, opened)) ? card.opens : undefined;
  const toggle = () => {
    setPressed(true);
    if (lists) onToggle(lists);
  };
  return { lists, toggle };
}

/** "Show all 4", or "Show 10 of 25" where the page has only the first rows of a longer queue. */
const showWords = ({ rows, total, what }: NonNullable<WorkCard['lists']>) =>
  [rows < total ? `Show ${rows} of ${total}` : `Show all ${total}`, what].filter(Boolean).join(' ');

/** The id of the lists under the cards (HomeScreen.tsx), which a card's "Show all" controls. */
export const openedListsId = 'home-opened-lists';

/** A person's own work in a few words, where other people's leads their page: a link to its screen, or the press that lists it. */
function YoursItem({ card, opened, onToggle }: { card: WorkCard } & Toggle) {
  const text = card.brief ?? card.label;
  const alert = card.alert && <span className={styles.workAlert}>{card.alert}</span>;
  const { lists, toggle } = useLists(card, { opened, onToggle });
  // A queue with a screen goes to it; one record alone goes to that record.
  const href = card.href ?? ((card.count ?? 0) <= 1 ? card.next?.href : undefined);
  if (lists)
    return (
      <AriaButton
        className={styles.yoursItem}
        aria-expanded={isOpen(lists, opened)}
        aria-controls={isOpen(lists, opened) ? openedListsId : undefined}
        onPress={toggle}
      >
        {text}
        {alert}
      </AriaButton>
    );
  // Several drafts have no list of their own to go to: "My recent work" further down has them.
  if (!href)
    return (
      <span className={styles.yoursItem}>
        {text}
        {alert}
      </span>
    );
  return (
    <Link className={styles.yoursItem} href={href}>
      {text}
      {alert}
    </Link>
  );
}

function WorkCardItem({ card, opened, onToggle }: { card: WorkCard } & Toggle) {
  const id = `home-work-${card.key}`;
  const { lists, toggle } = useLists(card, { opened, onToggle });
  return (
    <li className={card.wide ? `${styles.workCard} ${styles.workCardWide}` : styles.workCard} aria-labelledby={id}>
      {card.count !== undefined ? (
        <span className={styles.workCount} aria-hidden="true">
          {card.count}
        </span>
      ) : (
        <span className={styles.workIcon}>
          {card.group === 'records' ? <ClipboardCheck aria-hidden="true" /> : <BriefcaseBusiness aria-hidden="true" />}
        </span>
      )}
      <div className={styles.workBody}>
        <h3 id={id} className={styles.workTitle}>
          {/* The count is read with the title ("Reports to review, 2"); the large figure beside it is the same number. */}
          {card.href ? (
            <Link className="standaloneLink" href={card.href}>
              {card.label}
            </Link>
          ) : (
            card.label
          )}
          {card.count !== undefined && <span className="sr-only">, {card.count}</span>}
          {card.alert && <span className={styles.workAlert}>{card.alert}</span>}
        </h3>
        {card.next && (
          <p className={styles.workNext}>
            <span className={styles.workLead}>{card.next.lead}:</span>{' '}
            {card.next.href ? <Link href={card.next.href}>{card.next.text}</Link> : card.next.text}
          </p>
        )}
        {lists && (
          <AriaButton
            className={styles.workToggle}
            aria-expanded={isOpen(lists, opened)}
            aria-controls={isOpen(lists, opened) ? openedListsId : undefined}
            onPress={toggle}
          >
            {isOpen(lists, opened) || !card.lists ? 'Hide the list' : showWords(card.lists)}
            <span className="sr-only">: {card.label}</span>
          </AriaButton>
        )}
        {card.parts && (
          <ul className={styles.workParts}>
            {card.parts.map((part) => (
              <li key={part.key}>
                <Link href={part.href}>
                  <strong>{part.count}</strong> {part.label}
                </Link>
              </li>
            ))}
          </ul>
        )}
      </div>
    </li>
  );
}
