// The home page: the classic Index.razor's dashboard, over the routes /api/v1 already has (Documents/specs/web-home.md).
// The welcome line, a tile for each record area the user can read with its list and its new-record form, and the
// report review queues. The counts, the recent activity feed and the activity map have no route yet, so each is a link
// to the classic home page in its place. The counts are not taken from the record lists: a list read is audited as a
// list and names the records on its page, which the user never saw (the classic counts name none). A record type the user cannot read, its module switched off or its read
// permission missing, is not shown at all: no tile, no count, no queue (layout/areas.ts).
import { useEffect, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ExternalLink, FileText, Gavel, Plus, Ticket, Users } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { awaitingReviewQuery, returnedToMeQuery, type ReviewQueueItem } from './api';
import styles from './home.module.css';

/** The classic home page, which still has what the API has no route for. */
const classicHome = '/';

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
      <Counts user={user} />
      <AreaTiles user={user} />
      {can(Permissions.incidentRead) && (
        <ReviewQueues user={user} timeZone={settings?.timeZoneId} clock={settings?.timeDisplayFormat} />
      )}
      <ClassicOnly
        title="Recent activity"
        kicker="Activity feed"
        text="Your last 20 records, or your agency's when you have none yet, are on the classic home page for now."
      />
      {readableTypes(user) && (
        <ClassicOnly
          title="Activity map"
          kicker="Geospatial activity"
          text={`The map of recent ${readableTypes(user)} is on the classic home page for now.`}
        />
      )}
    </>
  );
}

/** "incidents, arrests and citations", of the types the user can read. */
function readableTypes(user: CurrentUser): string {
  const types = [
    [Permissions.incidentRead, 'incidents'],
    [Permissions.arrestRead, 'arrests'],
    [Permissions.citationRead, 'citations'],
  ]
    .filter(([p]) => hasPermission(user, p as string))
    .map(([, t]) => t as string);
  return types.length <= 1 ? (types[0] ?? '') : `${types.slice(0, -1).join(', ')} and ${types.at(-1)}`;
}

/**
 * The classic home's counts (new records of the past 7 days, open incidents, issued citations needing correction): a
 * link to them there until the API has a count route, for a user who can read one of those types.
 */
function Counts({ user }: { user: CurrentUser }) {
  const types = readableTypes(user);
  if (!types) return null;
  const statusParts = [
    hasPermission(user, Permissions.incidentRead) && 'open',
    hasPermission(user, Permissions.citationRead) && 'needing correction',
  ].filter(Boolean);
  const detail =
    statusParts.length > 0 ? `new in the past 7 days and ${statusParts.join(' or ')} now` : 'new in the past 7 days';
  return (
    <ClassicOnly
      title="Current records"
      kicker="Shift summary"
      text={`The counts of ${types}, ${detail}, are on the classic home page for now.`}
    />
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
        <Link className={styles.secondaryLink} to="/incidents" search={{}}>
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
        <Link className={styles.secondaryLink} to="/arrests" search={{}}>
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
        <Link className={styles.secondaryLink} to="/citations" search={{}}>
          View all <span className="sr-only">citations</span>
        </Link>
      ),
      // A new citation is still the classic page's (Documents/specs/web-citations.md).
      create: (
        <a className={styles.primaryLink} href="/citations/create">
          <Plus aria-hidden="true" />
          New <span className="sr-only">citation</span>
        </a>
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
 * (incident.approve) and reports returned to this author (incident.write), each only for a role its route admits. The
 * section shows only when one of them holds a report, or a read failed.
 */
function ReviewQueues({
  user,
  timeZone,
  clock,
}: {
  user: CurrentUser;
  timeZone: string | undefined;
  clock: string | undefined;
}) {
  const approver = hasPermission(user, Permissions.incidentApprove);
  const author = hasPermission(user, Permissions.incidentWrite);
  const awaiting = useQuery({ ...awaitingReviewQuery, enabled: approver });
  const returned = useQuery({ ...returnedToMeQuery, enabled: author });
  const when = (utc: string | null | undefined) =>
    utc && timeZone ? formatInstant(utcInstant(utc), timeZone, clock ?? '24h') : '—';
  const awaitingItems = awaiting.data?.items ?? [];
  const returnedItems = returned.data?.items ?? [];
  const error = awaiting.error ?? returned.error;
  if (awaitingItems.length === 0 && returnedItems.length === 0 && !error) return null;

  const awaitingColumns: DataColumn<ReviewQueueItem>[] = [
    { id: 'report', header: 'Report', isRowHeader: true, phone: 'title', cell: (i) => identifier(i) },
    { id: 'description', header: 'Description', cell: (i) => i.description || '—' },
    { id: 'submittedBy', header: 'Submitted by', cell: (i) => i.submittedByName || '—' },
    { id: 'submitted', header: 'Submitted', cell: (i) => when(i.submittedAtUtc) },
    {
      id: 'nibrs',
      header: 'NIBRS',
      cell: (i) =>
        i.nibrsErrorCount === 0 ? 'No errors' : `${i.nibrsErrorCount} error${i.nibrsErrorCount === 1 ? '' : 's'}`,
    },
  ];
  const returnedColumns: DataColumn<ReviewQueueItem>[] = [
    { id: 'report', header: 'Report', isRowHeader: true, phone: 'title', cell: (i) => identifier(i) },
    { id: 'toFix', header: 'To fix', cell: (i) => i.returnComments || '—' },
    { id: 'returnedBy', header: 'Returned by', cell: (i) => i.returnedByName || '—' },
    { id: 'returned', header: 'Returned', cell: (i) => when(i.returnedAtUtc) },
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
    </section>
  );
}

/** Something the classic home shows that the API has no route for yet: a link to it there, in its place. */
function ClassicOnly({ title, kicker, text }: { title: string; kicker: string; text: string }) {
  const id = `home-${title.toLowerCase().replace(/\s+/g, '-')}-title`;
  return (
    <section className={styles.section} aria-labelledby={id}>
      <div className={styles.sectionHeader}>
        <span className={styles.kicker}>{kicker}</span>
        <h2 id={id} className={styles.sectionTitle}>
          {title}
        </h2>
      </div>
      <p className={styles.muted}>
        {text}{' '}
        <a href={classicHome}>
          Open the classic home page <span className="sr-only">for {title.toLowerCase()}</span>{' '}
          <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
        </a>
      </p>
    </section>
  );
}
