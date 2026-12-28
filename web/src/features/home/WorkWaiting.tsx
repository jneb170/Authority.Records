// "Waiting for you" (Documents/specs/web-home.md): a card per queue that holds something, each with its count and the
// one to take first (workCards.ts). Every read is one the person may already make, asked only where their permissions
// admit it, so nobody is sent a refusal. The review queues and the user's own work are the same queries the sections
// further down the page read, so they are fetched once.
import { useQuery } from '@tanstack/react-query';
import { BriefcaseBusiness, CircleCheck } from 'lucide-react';
import { Link } from 'react-aria-components';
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
import { workCards, type Lead, type WorkCard } from './workCards';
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
  lead: Lead;
}

export function WorkWaiting({ can, lead }: WorkWaitingProps) {
  const incidents = can(Permissions.incidentRead);
  // The review queues and the user's own work, each under the rule its section further down asks it with (HomeScreen.tsx).
  const awaiting = useQuery({ ...awaitingReviewQuery, enabled: incidents && can(Permissions.incidentApprove) });
  const supplements = useQuery({
    ...awaitingSupplementReviewQuery,
    enabled: incidents && can(Permissions.incidentApprove),
  });
  const arrests = useQuery({ ...awaitingArrestReviewQuery, enabled: can(Permissions.arrestApprove) });
  const reopenRequests = useQuery({
    ...awaitingReopenRequestsQuery,
    enabled: incidents && can(Permissions.incidentReopen),
  });
  const returned = useQuery({ ...returnedToMeQuery, enabled: incidents && can(Permissions.incidentWrite) });
  const returnedArrests = useQuery({ ...arrestsReturnedToMeQuery, enabled: can(Permissions.arrestWrite) });
  const toFinish = useQuery({ ...supplementsToFinishQuery, enabled: incidents && can(Permissions.recordsWrite) });
  // Drafts are of incidents, arrests and citations: a reader of none has none ("My recent work" asks the same).
  const recentWork = useQuery({
    ...myRecentWorkQuery,
    enabled: [Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead].some(can),
  });
  // A case shows its incident: the server counts cases only for a reader of both.
  const cases = useQuery({ ...caseCountsQuery, enabled: can(Permissions.caseRead) && incidents });

  // The menu's own count, which it reads for the same person (layout/IncomingCount.tsx).
  const incoming = useQuery({ ...incomingCountsQuery, enabled: can(Permissions.interfaceReview) });
  // The queue lists only reports of records the reader may open: with no record read it is always empty (the menu's rule).
  const nibrsReader =
    can(Permissions.nibrsReport) &&
    [Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead].some(can);
  const nibrs = useQuery({ ...nibrsToFixQuery, enabled: nibrsReader });
  const nibrsRejected = useQuery({ ...nibrsRejectedQuery('Rejected'), enabled: nibrsReader });
  const nibrsRejectedAfter = useQuery({ ...nibrsRejectedQuery('RejectedAfterAcceptance'), enabled: nibrsReader });
  const duplicates = useQuery({ ...duplicateNamesQuery, enabled: can(Permissions.nameMerge) });
  const release = useQuery({ ...openReleaseRequestsQuery, enabled: can(Permissions.releaseRead) });
  const fieldContacts = useQuery({ ...fieldContactsToReviewQuery, enabled: can(Permissions.fieldContactReview) });
  // Records' check after approval (post-MVP item 14): asked only while the agency has it on. Off means off.
  const settings = useAgencySettings();
  const recordsReview = incidents && settings.data?.recordsReviewOn === true;
  const recordsToCheck = useQuery({
    ...reportsForRecordsQuery,
    enabled: recordsReview && can(Permissions.incidentRecordsCheck),
  });
  // A report sent back waits for somebody who may change it or answer.
  const recordsSentBack = useQuery({
    ...sentBackByRecordsQuery,
    enabled: recordsReview && can(Permissions.incidentWrite),
  });
  // A call that needs a report waits for somebody who may write one. The agency's are asked for only when the person
  // has none of their own, so someone new still sees what is owed.
  const reportWriter = can(Permissions.callRead) && can(Permissions.incidentWrite);
  const myCalls = useQuery({ ...callsNeedingReportQuery(true), enabled: reportWriter });
  const agencyCalls = useQuery({
    ...callsNeedingReportQuery(false),
    enabled: reportWriter && myCalls.data?.totalCount === 0,
  });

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
    ...(incidents && (can(Permissions.incidentRecordsCheck) || can(Permissions.incidentWrite)) ? [settings] : []),
    myCalls,
    agencyCalls,
  ];
  // A read that is not asked for is neither loading nor failed; one the browser holds back while it is offline has not
  // answered either.
  const loading = reads.some((r) => r.isLoading || (r.isPending && r.isPaused));
  // Any read that failed: the page must not say that nothing waits when it could not look.
  const unread = reads.some((r) => r.isError);
  // The sections further down say so themselves when their own read fails; here, only the reads this block alone makes.
  const error =
    cases.error ??
    incoming.error ??
    nibrs.error ??
    nibrsRejected.error ??
    nibrsRejectedAfter.error ??
    duplicates.error ??
    release.error ??
    fieldContacts.error ??
    recordsToCheck.error ??
    myCalls.error ??
    agencyCalls.error;

  const cards = workCards(
    {
      supervisor: can(Permissions.caseSupervise),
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
    lead,
  );

  return (
    <section className={styles.section} aria-labelledby="home-waiting-title">
      <div className={styles.sectionHeader}>
        <h2 id="home-waiting-title" className={styles.sectionTitle}>
          Waiting for you
        </h2>
      </div>
      {error ? <ProblemMessage error={error} action="Could not load everything that is waiting" /> : null}
      {cards.length > 0 ? (
        <ul className={styles.workCards}>
          {cards.map((card) => (
            <WorkCardItem key={card.key} card={card} />
          ))}
        </ul>
      ) : loading ? (
        <p className={styles.muted} role="status">
          Checking what is waiting…
        </p>
      ) : unread ? (
        // A read of this block alone says so above; one shared with a section further down says so there.
        !error && (
          <p className={styles.muted}>Some of what may be waiting could not be loaded. The sections below say which.</p>
        )
      ) : (
        <p className={styles.allClear}>
          <CircleCheck aria-hidden="true" />
          Nothing is waiting for you.
        </p>
      )}
    </section>
  );
}

function WorkCardItem({ card }: { card: WorkCard }) {
  const id = `home-work-${card.key}`;
  return (
    <li className={card.parts ? `${styles.workCard} ${styles.workCardWide}` : styles.workCard} aria-labelledby={id}>
      {card.count !== undefined ? (
        <span className={styles.workCount} aria-hidden="true">
          {card.count}
        </span>
      ) : (
        <span className={styles.workIcon}>
          <BriefcaseBusiness aria-hidden="true" />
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
