// The home page (Documents/specs/web-home.md): the work at once, in the order of this person's work. Under the welcome
// line: their notifications (Notifications.tsx); what is waiting for them, a card per queue that holds something
// (WorkWaiting.tsx); the agency's numbers, the counts against last year with a trend and the offense mix
// (AgencyNumbers.tsx, for reports.run); quick ways to start a record (StartActions.tsx); then the detail of the report
// review queues, the pinned records, "My recent work" and the user's open locks. Someone who writes their own reports
// gets the "New" actions first and their own work before the queues; someone whose permissions make other people's
// records their work (approving, records, cases) gets the queues first. The order follows what the person may do, never
// a role's name (leadOf, workCards.ts): agencies make their own roles. No section is asked for, or shown, without the
// permission its read needs, and one with nothing in it takes no room.
//
// Every figure is read through a request the person may already send. The numbers are the reports' own, counted over
// the records this reader may open and audited as a report run; a queue's card reads one row of its list and shows
// that row, so the audit trail names nothing the page did not show.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  arrestsReturnedToMeQuery,
  awaitingArrestReviewQuery,
  awaitingReopenRequestsQuery,
  awaitingReviewQuery,
  awaitingSupplementReviewQuery,
  returnedToMeQuery,
  supplementsToFinishQuery,
  type ArrestReviewQueueItem,
  type ReopenRequestQueueItem,
  type ReviewQueueItem,
  type SupplementQueueItem,
  type SupplementToFinish,
} from './api';
import { AgencyNumbers } from './AgencyNumbers';
import { MyLocks } from './MyLocks';
import { MyRecentWork } from './MyRecentWork';
import { Notifications } from './Notifications';
import { FeaturesLink } from '../features-page/FeaturesLink';
import { PinnedRecords } from '../pins/PinnedRecords';
import { RecentlyOpened } from '../recent/RecentlyOpened';
import { StartActions } from './StartActions';
import { TourStartPanel } from '../tour/TourStartPanel';
import { leadOf } from './workCards';
import { sentBackByRecordsQuery, type RecordsCheckItem } from './workQueries';
import { WorkWaiting } from './WorkWaiting';
import styles from './home.module.css';

/** Today in the agency's zone, as the classic page's header: "Friday, November 27, 2026". */
function todayIn(timeZone: string | undefined): string {
  if (!timeZone) return '';
  try {
    return new Intl.DateTimeFormat('en-US', {
      weekday: 'long',
      month: 'long',
      day: 'numeric',
      year: 'numeric',
      timeZone,
    }).format(new Date());
  } catch {
    // An unknown zone: no date rather than the browser's.
    return '';
  }
}

export function HomeScreen() {
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const can = (p: string) => hasPermission(user, p);

  useEffect(() => {
    document.title = 'Home — Authority Records';
  }, []);

  const today = settings ? todayIn(settings.timeZoneId) : '';
  // "My recent work" lists incidents, arrests, citations and names, each only for its read permission; with none of
  // them there is nothing it could list, so it is neither shown nor asked for.
  const readsRecords = [
    Permissions.incidentRead,
    Permissions.arrestRead,
    Permissions.citationRead,
    Permissions.nameRead,
  ].some(can);
  const name = user.displayName || user.email || 'Officer';
  const lead = leadOf(can);
  return (
    <>
      <PageHeader
        eyebrow="Operations dashboard"
        title="Home"
        meta={
          <>
            Welcome back, <strong>{name}</strong>
            {today && <> — {today}</>}
          </>
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {/* For a demo visitor: the guided tour. */}
      <TourStartPanel />
      {lead === 'field' && <StartActions can={can} />}
      {/* What happened to the user's work (roadmap 4.4). */}
      {can(Permissions.recordsRead) && <Notifications />}
      <WorkWaiting can={can} lead={lead} />
      {can(Permissions.reportsRun) && (
        <AgencyNumbers can={can} timeZone={settings?.timeZoneId} clock={settings?.timeDisplayFormat} />
      )}
      {lead === 'desk' && <StartActions can={can} />}
      {/* The arrest queues need arrest.approve or arrest.write alone, so a reviewer or author of arrests who doesn't read
          incidents still sees them. */}
      {(can(Permissions.incidentRead) || can(Permissions.arrestApprove) || can(Permissions.arrestWrite)) && (
        <ReviewQueues
          user={user}
          incidents={can(Permissions.incidentRead)}
          recordsReview={settings?.recordsReviewOn === true}
          timeZone={settings?.timeZoneId}
          clock={settings?.timeDisplayFormat}
        />
      )}
      {/* Beside "My recent work": the records the user pinned, read through the same visibility rules as everything else. */}
      {can(Permissions.recordsRead) && <PinnedRecords />}
      {/* The latest five the user opened, by the same rules; the Recent button in the header has them all (roadmap 5.1). */}
      {can(Permissions.recordsRead) && <RecentlyOpened />}
      {readsRecords && (
        <MyRecentWork
          timeZone={settings?.timeZoneId}
          clock={settings?.timeDisplayFormat}
          showsDrafts={[Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead].some(can)}
        />
      )}
      {/* The user's own open locks, with a way to open each record or let the lock go; the server lists only theirs. */}
      {can(Permissions.recordsRead) && <MyLocks timeZone={settings?.timeZoneId} clock={settings?.timeDisplayFormat} />}
      <FeaturesLink />
    </>
  );
}

const identifier = (i: ReviewQueueItem) => i.incidentNum?.trim() || `#${i.recordNumber}`;

/**
 * The report review queues (roadmap 1.1), as the classic ReviewQueuesSection: reports awaiting this reviewer
 * (incident.approve), supplements awaiting this reviewer (incident.approve, 1.1 PR 6: each opens its report, whose narratives
 * carry its review; post-MVP item 3 wrote supplements on reports with no case), reports returned to this author (incident.write), approved reports
 * Records sent back to this author for a correction (incident.write, only while the agency has Records check reports: post-MVP item 14), the supplements this
 * writer still owes, not submitted or returned (records.write with incident.read, post-MVP item 3 PR 2), arrest reports awaiting this reviewer
 * (arrest.approve, 1.1 PR 7), arrest reports returned to this author with what to fix (arrest.write, #499) and requests to reopen a closed report awaiting this decider (incident.reopen, 1.1 PR 8),
 * each only for a role its route admits. The section shows only when one of them holds a report, or a read failed.
 */
function ReviewQueues({
  user,
  incidents,
  recordsReview,
  timeZone,
  clock,
}: {
  user: CurrentUser;
  /** The user reads incidents: only then are the incident queues asked for. */
  incidents: boolean;
  /** The agency has Records check approved reports. */
  recordsReview: boolean;
  timeZone: string | undefined;
  clock: string | undefined;
}) {
  const approver = incidents && hasPermission(user, Permissions.incidentApprove);
  const author = incidents && hasPermission(user, Permissions.incidentWrite);
  const awaiting = useQuery({ ...awaitingReviewQuery, enabled: approver });
  const supplements = useQuery({ ...awaitingSupplementReviewQuery, enabled: approver });
  const returned = useQuery({ ...returnedToMeQuery, enabled: author });
  const sentBack = useQuery({ ...sentBackByRecordsQuery, enabled: author && recordsReview });
  // A supplement's writer need not write reports (a case's investigator, a named officer): records.write is what
  // submitting one asks, and the server lists only the reports the user can read.
  const supplementWriter = incidents && hasPermission(user, Permissions.recordsWrite);
  const toFinish = useQuery({ ...supplementsToFinishQuery, enabled: supplementWriter });
  const arrestApprover = hasPermission(user, Permissions.arrestApprove);
  const arrests = useQuery({ ...awaitingArrestReviewQuery, enabled: arrestApprover });
  const arrestAuthor = hasPermission(user, Permissions.arrestWrite);
  const returnedArrests = useQuery({ ...arrestsReturnedToMeQuery, enabled: arrestAuthor });
  const reopener = incidents && hasPermission(user, Permissions.incidentReopen);
  const reopenRequests = useQuery({ ...awaitingReopenRequestsQuery, enabled: reopener });
  const when = (utc: string | null | undefined) =>
    utc && timeZone ? formatInstant(utcInstant(utc), timeZone, clock ?? '24h') : '—';
  const awaitingItems = awaiting.data?.items ?? [];
  const supplementItems = supplements.data?.items ?? [];
  const returnedItems = returned.data?.items ?? [];
  const sentBackItems = sentBack.data?.items ?? [];
  const toFinishItems = toFinish.data?.items ?? [];
  const arrestItems = arrests.data?.items ?? [];
  const returnedArrestItems = returnedArrests.data?.items ?? [];
  const reopenItems = reopenRequests.data?.items ?? [];
  const error =
    awaiting.error ??
    supplements.error ??
    returned.error ??
    sentBack.error ??
    toFinish.error ??
    arrests.error ??
    returnedArrests.error ??
    reopenRequests.error;
  if (
    awaitingItems.length === 0 &&
    supplementItems.length === 0 &&
    returnedItems.length === 0 &&
    sentBackItems.length === 0 &&
    toFinishItems.length === 0 &&
    arrestItems.length === 0 &&
    returnedArrestItems.length === 0 &&
    reopenItems.length === 0 &&
    !error
  )
    return null;

  const awaitingColumns: DataColumn<ReviewQueueItem>[] = [
    { id: 'report', header: 'Report', width: 7, isRowHeader: true, phone: 'title', cell: (i) => identifier(i) },
    { id: 'description', header: 'Description', width: 16, cell: (i) => i.description || '—' },
    { id: 'submittedBy', header: 'Submitted by', width: 9, cell: (i) => i.submittedByName || '—' },
    { id: 'submitted', header: 'Submitted', width: 11.5, cell: (i) => when(i.submittedAtUtc) },
    {
      id: 'nibrs',
      header: 'NIBRS',
      width: 6,
      cell: (i) =>
        i.nibrsErrorCount === 0 ? 'No errors' : `${i.nibrsErrorCount} error${i.nibrsErrorCount === 1 ? '' : 's'}`,
    },
  ];
  const supplementColumns: DataColumn<SupplementQueueItem>[] = [
    {
      id: 'supplement',
      header: 'Supplement',
      width: 13,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => i.title || '—',
    },
    { id: 'report', header: 'Report', width: 7, cell: (i) => i.incidentNum?.trim() || `#${i.recordNumber}` },
    { id: 'writtenBy', header: 'Written by', width: 9, cell: (i) => i.writtenByName || '—' },
    { id: 'submitted', header: 'Submitted', width: 11.5, cell: (i) => when(i.submittedAtUtc) },
  ];
  const returnedColumns: DataColumn<ReviewQueueItem>[] = [
    { id: 'report', header: 'Report', width: 7, isRowHeader: true, phone: 'title', cell: (i) => identifier(i) },
    { id: 'toFix', header: 'To fix', width: 14, cell: (i) => i.returnComments || '—' },
    { id: 'returnedBy', header: 'Returned by', width: 9, cell: (i) => i.returnedByName || '—' },
    { id: 'returned', header: 'Returned', width: 11.5, cell: (i) => when(i.returnedAtUtc) },
  ];
  const sentBackColumns: DataColumn<RecordsCheckItem>[] = [
    {
      id: 'report',
      header: 'Report',
      width: 7,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => i.incidentNum?.trim() || `#${i.recordNumber}`,
    },
    { id: 'toCorrect', header: 'What to correct', width: 14, cell: (i) => i.lastNote || '—' },
    { id: 'sentBackBy', header: 'Sent back by', width: 9, cell: (i) => i.lastByName || '—' },
    { id: 'sentBack', header: 'Sent back', width: 11.5, cell: (i) => when(i.lastAtUtc) },
  ];
  const toFinishColumns: DataColumn<SupplementToFinish>[] = [
    {
      id: 'supplement',
      header: 'Supplement',
      width: 13,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => i.title || '—',
    },
    { id: 'report', header: 'Report', width: 7, cell: (i) => i.incidentNum?.trim() || `#${i.recordNumber}` },
    { id: 'standing', header: 'Where it stands', width: 9, cell: (i) => i.reviewStatusLabel },
    { id: 'toFix', header: 'To fix', width: 14, cell: (i) => i.returnComments || '—' },
    { id: 'since', header: 'Since', width: 11.5, cell: (i) => when(i.sinceUtc) },
  ];
  const arrestColumns: DataColumn<ArrestReviewQueueItem>[] = [
    {
      id: 'arrest',
      header: 'Arrest',
      width: 8,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => i.arrestNum?.trim() || `#${i.recordNumber}`,
    },
    { id: 'submittedBy', header: 'Submitted by', width: 9, cell: (i) => i.submittedByName || '—' },
    { id: 'submitted', header: 'Submitted', width: 11.5, cell: (i) => when(i.submittedAtUtc) },
  ];
  const returnedArrestColumns: DataColumn<ArrestReviewQueueItem>[] = [
    {
      id: 'arrest',
      header: 'Arrest',
      width: 8,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => i.arrestNum?.trim() || `#${i.recordNumber}`,
    },
    { id: 'toFix', header: 'To fix', width: 14, cell: (i) => i.returnComments || '—' },
    { id: 'returnedBy', header: 'Returned by', width: 9, cell: (i) => i.returnedByName || '—' },
    { id: 'returned', header: 'Returned', width: 11.5, cell: (i) => when(i.returnedAtUtc) },
  ];
  const reopenColumns: DataColumn<ReopenRequestQueueItem>[] = [
    {
      id: 'report',
      header: 'Report',
      width: 7,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => i.incidentNum?.trim() || `#${i.recordNumber}`,
    },
    { id: 'reason', header: 'Reason', cell: (i) => i.reason || '—' },
    { id: 'requestedBy', header: 'Asked by', cell: (i) => i.requestedByName || '—' },
    { id: 'requested', header: 'Asked', cell: (i) => when(i.requestedAtUtc) },
  ];
  return (
    <section className={styles.section} aria-labelledby="home-review-title">
      <div className={styles.sectionHeader}>
        <span className={styles.kicker}>Report review</span>
        <h2 id="home-review-title" className={styles.sectionTitle}>
          Reports needing you
        </h2>
      </div>
      {error ? <ProblemMessage error={error} action="Could not load the review queues" /> : null}
      {awaitingItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            Awaiting my review <span className={styles.badge}>{awaiting.data?.totalCount}</span>
          </h3>
          <DataTable
            label="Reports awaiting my review"
            columns={awaitingColumns}
            rows={awaitingItems}
            rowKey={(i) => i.reviewId}
            rowHref={(i) => `/app/incidents/${i.incidentId}`}
          />
        </div>
      )}
      {supplementItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            Supplements awaiting my review <span className={styles.badge}>{supplements.data?.totalCount}</span>
          </h3>
          <DataTable
            label="Supplements awaiting my review"
            columns={supplementColumns}
            rows={supplementItems}
            rowKey={(i) => i.reviewId}
            // Decided on the incident, whose narratives carry each supplement's review: a supplement is the report's now,
            // and one on a report with no case (written on the incident, post-MVP item 3) has no case page to go to.
            rowHref={(i) => `/app/incidents/${i.incidentId}`}
          />
        </div>
      )}
      {arrestItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            Arrest reports awaiting my review <span className={styles.badge}>{arrests.data?.totalCount}</span>
          </h3>
          <DataTable
            label="Arrest reports awaiting my review"
            columns={arrestColumns}
            rows={arrestItems}
            rowKey={(i) => i.reviewId}
            rowHref={(i) => `/app/arrests/${i.arrestId}`}
          />
        </div>
      )}
      {reopenItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            Requests to reopen <span className={styles.badge}>{reopenRequests.data?.totalCount}</span>
          </h3>
          <DataTable
            label="Requests to reopen a closed report"
            columns={reopenColumns}
            rows={reopenItems}
            rowKey={(i) => i.requestId}
            rowHref={(i) => `/app/incidents/${i.incidentId}`}
          />
        </div>
      )}
      {returnedItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            Returned to me <span className={styles.badge}>{returned.data?.totalCount}</span>
          </h3>
          <DataTable
            label="Reports returned to me"
            columns={returnedColumns}
            rows={returnedItems}
            rowKey={(i) => i.reviewId}
            rowHref={(i) => `/app/incidents/${i.incidentId}`}
          />
        </div>
      )}
      {sentBackItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            Sent back by Records <span className={styles.badge}>{sentBack.data?.totalCount}</span>
          </h3>
          <DataTable
            label="Reports sent back by Records"
            columns={sentBackColumns}
            rows={sentBackItems}
            rowKey={(i) => i.incidentId}
            rowHref={(i) => `/app/incidents/${i.incidentId}`}
          />
        </div>
      )}
      {toFinishItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            My supplements to finish <span className={styles.badge}>{toFinish.data?.totalCount}</span>
          </h3>
          <DataTable
            label="My supplements to finish"
            columns={toFinishColumns}
            rows={toFinishItems}
            rowKey={(i) => i.narrativeId}
            // The report's narratives carry the supplement and its review, where it is submitted or fixed.
            rowHref={(i) => `/app/incidents/${i.incidentId}`}
          />
        </div>
      )}
      {returnedArrestItems.length > 0 && (
        <div className={styles.queue}>
          <h3 className={styles.queueTitle}>
            Arrest reports returned to me <span className={styles.badge}>{returnedArrests.data?.totalCount}</span>
          </h3>
          <DataTable
            label="Arrest reports returned to me"
            columns={returnedArrestColumns}
            rows={returnedArrestItems}
            rowKey={(i) => i.reviewId}
            rowHref={(i) => `/app/arrests/${i.arrestId}`}
          />
        </div>
      )}
    </section>
  );
}
