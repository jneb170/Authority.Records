// The home page (Documents/specs/web-home.md), over routes /api/v1 already had and the one added for it, GET /me/recent-work.
// The welcome line, a tile for each record area the user can read with its list and its new-record form, the report
// review queues, "My recent work" (the user's own drafts and recently changed records, MyRecentWork.tsx, from
// GET /me/recent-work), and for case.read with incident.read the work waiting for this user (the case queue counts, each a link to its list, a zero
// left out; no task rows: the my-tasks route is audited as a list of up to 500 cases). The classic home's agency-wide
// counts, recent activity feed and activity map are dropped from this page by decision (Documents/specs/web-home.md): home shows the work waiting for the person signed
// in, and agency counts and the map belong on a future analytics page. The agency feed's place is taken by the user's
// own recent work, which never falls back to colleagues' records. Nothing here is counted from the record lists:
// a list read is audited as a list and names the records on its page, which the user never saw. A record type the user
// cannot read, its module switched off or its read permission missing, is not shown at all (layout/areas.ts).
import { useEffect, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { FileText, Gavel, Plus, Ticket, Users } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { caseCountsQuery } from '../cases/api';
import { workWaiting } from './workWaiting';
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
import { MyLocks } from './MyLocks';
import { MyRecentWork } from './MyRecentWork';
import { FeaturesLink } from '../features-page/FeaturesLink';
import { PinnedRecords } from '../pins/PinnedRecords';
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
      <AreaTiles user={user} />
      {/* The arrest queues need arrest.approve or arrest.write alone, so a reviewer or author of arrests who doesn't read
          incidents still sees them. */}
      {(can(Permissions.incidentRead) || can(Permissions.arrestApprove) || can(Permissions.arrestWrite)) && (
        <ReviewQueues
          user={user}
          incidents={can(Permissions.incidentRead)}
          timeZone={settings?.timeZoneId}
          clock={settings?.timeDisplayFormat}
        />
      )}
      {/* Beside "My recent work": the records the user pinned, read through the same visibility rules as everything else. */}
      {can(Permissions.recordsRead) && <PinnedRecords />}
      {readsRecords && (
        <MyRecentWork
          timeZone={settings?.timeZoneId}
          clock={settings?.timeDisplayFormat}
          showsDrafts={[Permissions.incidentRead, Permissions.arrestRead, Permissions.citationRead].some(can)}
        />
      )}
      {/* The user's own open locks, with a way to open each record or let the lock go; the server lists only theirs. */}
      {can(Permissions.recordsRead) && <MyLocks timeZone={settings?.timeZoneId} clock={settings?.timeDisplayFormat} />}
      {/* A case shows its incident: the server counts cases only for a reader of both (RecordAccess.CanReadCases), as the
          case screens and the menu ask (cases/routes.tsx). */}
      {can(Permissions.caseRead) && can(Permissions.incidentRead) && (
        <WorkWaiting supervisor={can(Permissions.caseSupervise)} />
      )}
      <FeaturesLink />
    </>
  );
}

interface Tile {
  key: string;
  title: string;
  text: string;
  icon: ReactNode;
  read: string;
  write: string;
  list: ReactNode;
  create: ReactNode;
}

/** A tile for each record area the user can read, as the classic home's grid: its list, and New where they may write. */
function AreaTiles({ user }: { user: CurrentUser }) {
  const tiles: Tile[] = [
    {
      key: 'incidents',
      title: 'Incidents',
      text: 'Capture, review, and update incident reports from a single records workspace.',
      icon: <FileText aria-hidden="true" />,
      read: Permissions.incidentRead,
      write: Permissions.incidentWrite,
      list: (
        <Link className={styles.secondaryLink} to="/incidents" search={{ everything: true }}>
          View all <span className="sr-only">incidents</span>
        </Link>
      ),
      create: (
        <Link className={styles.primaryLink} to="/incidents/new" search={{}}>
          <Plus aria-hidden="true" />
          New <span className="sr-only">incident</span>
        </Link>
      ),
    },
    {
      key: 'arrests',
      title: 'Arrests',
      text: 'Review booking details, status changes, and follow-up activity for arrest records.',
      icon: <Gavel aria-hidden="true" />,
      read: Permissions.arrestRead,
      write: Permissions.arrestWrite,
      list: (
        <Link className={styles.secondaryLink} to="/arrests" search={{ everything: true }}>
          View all <span className="sr-only">arrests</span>
        </Link>
      ),
      create: (
        <Link className={styles.primaryLink} to="/arrests/new" search={{}}>
          <Plus aria-hidden="true" />
          New <span className="sr-only">arrest</span>
        </Link>
      ),
    },
    {
      key: 'citations',
      title: 'Citations',
      text: 'Issue, review, and track citation records with direct access to updates and history.',
      icon: <Ticket aria-hidden="true" />,
      read: Permissions.citationRead,
      write: Permissions.citationWrite,
      list: (
        <Link className={styles.secondaryLink} to="/citations" search={{ everything: true }}>
          View all <span className="sr-only">citations</span>
        </Link>
      ),
      create: (
        <Link className={styles.primaryLink} to="/citations/new" search={{}}>
          <Plus aria-hidden="true" />
          New <span className="sr-only">citation</span>
        </Link>
      ),
    },
    {
      key: 'names',
      title: 'Names',
      text: 'Search the Master Name Index for cross-record lookups and subject history review.',
      icon: <Users aria-hidden="true" />,
      read: Permissions.nameRead,
      write: Permissions.nameWrite,
      list: (
        <Link className={styles.secondaryLink} to="/names" search={{}}>
          View all <span className="sr-only">names</span>
        </Link>
      ),
      create: (
        <Link className={styles.primaryLink} to="/names/new" search={{}}>
          <Plus aria-hidden="true" />
          New <span className="sr-only">name</span>
        </Link>
      ),
    },
  ];
  const shown = tiles.filter((t) => hasPermission(user, t.read));
  if (shown.length === 0) return null;
  return (
    <section className={styles.section} aria-labelledby="home-areas-title">
      <h2 id="home-areas-title" className="sr-only">
        Records
      </h2>
      <ul className={styles.tiles}>
        {shown.map((t) => (
          <li key={t.key} className={styles.tile}>
            <div className={styles.tileBody}>
              <span className={styles.tileIcon}>{t.icon}</span>
              <div>
                <h3 className={styles.tileTitle}>{t.title}</h3>
                <p className={styles.tileText}>{t.text}</p>
              </div>
            </div>
            <div className={styles.tileActions}>
              {t.list}
              {hasPermission(user, t.write) && t.create}
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
}

const identifier = (i: ReviewQueueItem) => i.incidentNum?.trim() || `#${i.recordNumber}`;

/**
 * The report review queues (roadmap 1.1), as the classic ReviewQueuesSection: reports awaiting this reviewer
 * (incident.approve), supplements awaiting this reviewer (incident.approve, 1.1 PR 6: each opens its report, whose narratives
 * carry its review; post-MVP item 3 wrote supplements on reports with no case), reports returned to this author (incident.write), the supplements this
 * writer still owes, not submitted or returned (records.write with incident.read, post-MVP item 3 PR 2), arrest reports awaiting this reviewer
 * (arrest.approve, 1.1 PR 7), arrest reports returned to this author with what to fix (arrest.write, #499) and requests to reopen a closed report awaiting this decider (incident.reopen, 1.1 PR 8),
 * each only for a role its route admits. The section shows only when one of them holds a report, or a read failed.
 */
function ReviewQueues({
  user,
  incidents,
  timeZone,
  clock,
}: {
  user: CurrentUser;
  /** The user reads incidents: only then are the incident queues asked for. */
  incidents: boolean;
  timeZone: string | undefined;
  clock: string | undefined;
}) {
  const approver = incidents && hasPermission(user, Permissions.incidentApprove);
  const author = incidents && hasPermission(user, Permissions.incidentWrite);
  const awaiting = useQuery({ ...awaitingReviewQuery, enabled: approver });
  const supplements = useQuery({ ...awaitingSupplementReviewQuery, enabled: approver });
  const returned = useQuery({ ...returnedToMeQuery, enabled: author });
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
  const toFinishItems = toFinish.data?.items ?? [];
  const arrestItems = arrests.data?.items ?? [];
  const returnedArrestItems = returnedArrests.data?.items ?? [];
  const reopenItems = reopenRequests.data?.items ?? [];
  const error =
    awaiting.error ??
    supplements.error ??
    returned.error ??
    toFinish.error ??
    arrests.error ??
    returnedArrests.error ??
    reopenRequests.error;
  if (
    awaitingItems.length === 0 &&
    supplementItems.length === 0 &&
    returnedItems.length === 0 &&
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

/**
 * The work waiting for this user (case.read with incident.read, as the server counts cases): the case queue counts, each a link to its list, a zero left out. Only
 * GET /cases/counts is read (a reference read that names no records). The task list is not: GET /cases/my-tasks is
 * audited as a list naming up to 500 cases, which home would log as viewed though it shows a few, so "My open tasks"
 * and "My overdue tasks" link to the Cases screen's My tasks tab, where every row is shown.
 */
function WorkWaiting({ supervisor }: { supervisor: boolean }) {
  const counts = useQuery(caseCountsQuery);
  const items = counts.data ? workWaiting(counts.data, supervisor) : [];
  const error = counts.error;
  if (items.length === 0 && !error) return null;
  return (
    <section className={styles.section} aria-labelledby="home-work-title">
      <div className={styles.sectionHeader}>
        <span className={styles.kicker}>Cases</span>
        <h2 id="home-work-title" className={styles.sectionTitle}>
          Work waiting
        </h2>
      </div>
      {error ? <ProblemMessage error={error} action="Could not load the work waiting" /> : null}
      {items.length > 0 && (
        <ul className={styles.tiles}>
          {items.map((i) => (
            <li key={i.key} className={styles.tile}>
              <Link className={styles.secondaryLink} to="/cases" search={{ queue: i.queue }}>
                <span className={styles.badge}>{i.count}</span> {i.label}
              </Link>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
