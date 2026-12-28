// The home page (Documents/specs/web-home.md): the work at once, by this person's job. Permission says what a person may
// do; home shows what their job is (layout.ts). Under the welcome line: the buttons that start a record, first only for
// somebody who writes their own reports (StartActions.tsx); their notifications (Notifications.tsx); what is waiting for
// them, a card per queue of their kinds of work that holds something (WorkWaiting.tsx), and the lists a card opened; the
// records they pinned, opened and worked on and their open locks, each only while it holds something; the agency's
// numbers at the foot, in full, as three counts or not at all (AgencyNumbers.tsx, for reports.run); and one line that
// offers the other queues the person may work, which are read only when they ask. Which kinds of work, where the buttons
// stand and how much of the numbers come from the roles the person holds, and an agency, a role or the person can
// choose otherwise (the five Home settings). No section is asked for, or shown, without the permission its read needs.
//
// Every figure is read through a request the person may already send. The numbers are the reports' own, counted over
// the records this reader may open and audited as a report run; a queue's card reads one row of its list and shows
// that row, so the audit trail names nothing the page did not show.
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useAgencySettings } from '../../api/agency';
import { mySettingsQuery } from '../../api/mySettings';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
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
import { areaNames, homeLayout, otherAreas, type WorkArea } from './layout';
import { reviewQueues, type QueueKey } from './workCards';
import { sentBackByRecordsQuery, type RecordsCheckItem } from './workQueries';
import { openedListsId, WorkWaiting } from './WorkWaiting';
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
  // The person's own choice, their role's or their agency's, over the page of their roles. Where the settings could not
  // be read, the page of their roles: a preference never keeps the page from showing. Until they are read (the shell has
  // usually read them already), the parts they decide wait: a queue the person's page leaves out is not read first and
  // then taken away.
  // One try, as the other screens that wait for them. Once they have been asked for, the page stays: a later read that fails
  // again must not take it away and read every list anew.
  const mine = useQuery({ ...mySettingsQuery, retry: false });
  const ready = mine.isFetched || !mine.isLoading;
  const chosen = homeLayout(user.roles, can, mine.data);
  // The other queues the person may work, shown for this visit once they ask (the line at the foot).
  const [more, setMore] = useState(false);
  const others = otherAreas(chosen, can);
  const areas: WorkArea[] = more ? [...chosen.areas, ...others] : chosen.areas;
  // The lists opened from the cards.
  const [opened, setOpened] = useState<ReadonlySet<QueueKey>>(new Set());
  const toggle = (queues: QueueKey[]) =>
    setOpened((now) => {
      const next = new Set(now);
      const open = queues.every((q) => next.has(q));
      for (const q of queues) {
        if (open) next.delete(q);
        else next.add(q);
      }
      return next;
    });
  // A review list stands only while the page shows that work: "Hide them" takes its list with its card.
  const listed = areas.includes('review') ? opened : new Set([...opened].filter((q) => !reviewQueues.has(q)));
  const start = <StartActions can={can} />;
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
      {ready ? (
        <>
          {chosen.newButtons === 'first' && start}
          {/* What happened to the user's work (roadmap 4.4). */}
          {can(Permissions.recordsRead) && <Notifications />}
          <WorkWaiting
            can={can}
            areas={areas}
            // What the agency owes on its calls: for somebody whose page starts reports, shown with their own work, or
            // with the reports they review. Not on a page that shows other work only (the records unit's, the case queues).
            agencyCalls={chosen.newButtons !== 'none' && (chosen.areas.length === 0 || chosen.areas.includes('review'))}
            ownFirst={chosen.areas.length === 0}
            opened={listed}
            onToggle={toggle}
          />
          {listed.size > 0 && (
            <OpenedLists
              user={user}
              opened={listed}
              timeZone={settings?.timeZoneId}
              clock={settings?.timeDisplayFormat}
            />
          )}
          {chosen.newButtons === 'lower' && start}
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
          {can(Permissions.recordsRead) && (
            <MyLocks timeZone={settings?.timeZoneId} clock={settings?.timeDisplayFormat} />
          )}
          {chosen.numbers !== 'none' && can(Permissions.reportsRun) && (
            <AgencyNumbers
              can={can}
              timeZone={settings?.timeZoneId}
              clock={settings?.timeDisplayFormat}
              size={chosen.numbers}
              cases={areas.includes('cases')}
            />
          )}
          {others.length > 0 && <OtherWork areas={others} shown={more} onChange={setMore} />}
        </>
      ) : (
        // One wait for the whole page: a part shown first would read its lists, and its neighbour would read them again.
        <p className={styles.muted} role="status">
          Checking what is waiting…
        </p>
      )}
      <FeaturesLink />
    </>
  );
}

const sentence = (words: string[]) =>
  words.length < 3 ? words.join(' and ') : `${words.slice(0, -1).join(', ')} and ${words.at(-1)}`;

/**
 * The queues the person may work that their page leaves out: a night sergeant covering for the records unit is one press
 * away from its queues, and until that press none of them is read.
 */
function OtherWork({
  areas,
  shown,
  onChange,
}: {
  areas: WorkArea[];
  shown: boolean;
  onChange: (shown: boolean) => void;
}) {
  const names = sentence(areas.map((area) => areaNames[area]));
  return (
    <section className={styles.otherWork} aria-label="Other work you can do">
      <p>
        {shown
          ? `Showing ${names} under “Waiting for you”, until you leave this page.`
          : `You can also work ${names}. Your home page leaves them out.`}
      </p>
      <Button variant="quiet" aria-expanded={shown} onPress={() => onChange(!shown)}>
        {shown ? 'Hide them' : 'Show them'}
      </Button>
    </section>
  );
}

const identifier = (i: ReviewQueueItem) => i.incidentNum?.trim() || `#${i.recordNumber}`;

/**
 * The lists a card of "Waiting for you" opened (WorkWaiting.tsx): the queues that have no screen of their own. Reports
 * awaiting this reviewer and supplements awaiting this reviewer (incident.approve: each opens its report, whose narratives
 * carry the supplement's review), arrest reports awaiting this reviewer (arrest.approve), requests to reopen a closed
 * report awaiting this decider (incident.reopen), reports returned to this author (incident.write), approved reports
 * Records sent back to this author (incident.write, while the agency has Records check reports: post-MVP item 14), the
 * supplements this writer still owes (records.write with incident.read) and arrest reports returned to this author
 * (arrest.write). Each is the read its card already made, so opening a list asks the server nothing new, and a list is
 * asked for only where its card is.
 */
// The card's own answer: a list opening is not another read of its queue, nor another line in the audit log.
const asRead = { refetchOnMount: false, staleTime: Infinity } as const;

function OpenedLists({
  user,
  opened,
  timeZone,
  clock,
}: {
  user: CurrentUser;
  opened: ReadonlySet<QueueKey>;
  timeZone: string | undefined;
  clock: string | undefined;
}) {
  const incidents = hasPermission(user, Permissions.incidentRead);
  const approver = incidents && hasPermission(user, Permissions.incidentApprove);
  const author = incidents && hasPermission(user, Permissions.incidentWrite);
  const awaiting = useQuery({ ...awaitingReviewQuery, ...asRead, enabled: approver && opened.has('awaiting') });
  const supplements = useQuery({
    ...awaitingSupplementReviewQuery,
    ...asRead,
    enabled: approver && opened.has('supplements'),
  });
  const returned = useQuery({ ...returnedToMeQuery, ...asRead, enabled: author && opened.has('returned') });
  const sentBack = useQuery({ ...sentBackByRecordsQuery, ...asRead, enabled: author && opened.has('sentBack') });
  // A supplement's writer need not write reports (a case's investigator, a named officer): records.write is what
  // submitting one asks, and the server lists only the reports the user can read.
  const supplementWriter = incidents && hasPermission(user, Permissions.recordsWrite);
  const toFinish = useQuery({
    ...supplementsToFinishQuery,
    ...asRead,
    enabled: supplementWriter && opened.has('toFinish'),
  });
  const arrestApprover = hasPermission(user, Permissions.arrestApprove);
  const arrests = useQuery({
    ...awaitingArrestReviewQuery,
    ...asRead,
    enabled: arrestApprover && opened.has('arrests'),
  });
  const arrestAuthor = hasPermission(user, Permissions.arrestWrite);
  const returnedArrests = useQuery({
    ...arrestsReturnedToMeQuery,
    ...asRead,
    enabled: arrestAuthor && opened.has('returnedArrests'),
  });
  const reopener = incidents && hasPermission(user, Permissions.incidentReopen);
  const reopenRequests = useQuery({
    ...awaitingReopenRequestsQuery,
    ...asRead,
    enabled: reopener && opened.has('reopen'),
  });
  const when = (utc: string | null | undefined) =>
    utc && timeZone ? formatInstant(utcInstant(utc), timeZone, clock ?? '24h') : '—';
  const awaitingItems = (opened.has('awaiting') && awaiting.data?.items) || [];
  const supplementItems = (opened.has('supplements') && supplements.data?.items) || [];
  const returnedItems = (opened.has('returned') && returned.data?.items) || [];
  const sentBackItems = (opened.has('sentBack') && sentBack.data?.items) || [];
  const toFinishItems = (opened.has('toFinish') && toFinish.data?.items) || [];
  const arrestItems = (opened.has('arrests') && arrests.data?.items) || [];
  const returnedArrestItems = (opened.has('returnedArrests') && returnedArrests.data?.items) || [];
  const reopenItems = (opened.has('reopen') && reopenRequests.data?.items) || [];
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
    // What a read could not load is said in "Waiting for you", whose cards make the same reads.
    <section id={openedListsId} className={styles.section} aria-labelledby="home-review-title">
      <h2 id="home-review-title" className="sr-only">
        The lists you opened
      </h2>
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
