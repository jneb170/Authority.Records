// "Waiting for you" on the home page (Documents/specs/web-home.md): one card per queue that holds something, with how
// many wait and the one to take first, in the order of the work the person does. What a card is built from is a read the
// person may already make (the review queues, the case counts, the menu's count of incoming items, and the queues of
// workQueries.ts); a queue they may not read was never asked, so it is undefined here and has no card. A queue that holds
// nothing has no card either: an empty part takes no space.
//
// A card names records by their numbers and what the queue itself says of them. It never shows a person's name: the
// screens that do apply the rules for protected names, and home does not repeat them.
import { Permissions } from '../../auth/permissions';
import type { CaseCounts } from '../cases/api';
import { formatDate } from '../reports/format';
import type { components } from '../../api/schema.gen';
import type {
  ArrestReviewQueueItem,
  MyRecentWork,
  ReopenRequestQueueItem,
  ReviewQueueItem,
  SupplementQueueItem,
  SupplementToFinish,
} from './api';
import { recordHref, reviewLabel } from './recentWork';
import type {
  CallItem,
  DuplicatePage,
  FieldContactItem,
  NibrsQueueItem,
  NibrsSubmittedItem,
  ReleaseRequestItem,
} from './workQueries';

/**
 * Whose work a card is, which orders the cards: what waits for the person's decision, the records unit's queues, the
 * case queues, their own, and what the agency owes that nobody has taken yet.
 */
export type WorkGroup = 'review' | 'records' | 'cases' | 'yours' | 'agency';

export interface WorkCard {
  key: string;
  group: WorkGroup;
  label: string;
  /** How many wait. A card of several queues (`parts`) has no one figure: a case can wait in two of them. */
  count?: number;
  /** The queues of a card that gathers several, each with its own count and list ("4 to screen"). */
  parts?: { key: string; count: number; label: string; href: string }[];
  /** The queue's own screen, where it has one; a review queue is listed further down this page instead. */
  href?: string;
  /** The one to take first, as the queue orders it. */
  next?: {
    /** "Oldest", "Next due", "Latest", "Strongest". */
    lead: string;
    text: string;
    href?: string;
  };
  /** Said beside the count, in words: "1 overdue". Colour only repeats it. */
  alert?: string;
}

interface Paged<T> {
  items: T[];
  totalCount: number;
}

type SuggestionCounts = components['schemas']['SuggestionCountsDto'];

export interface WorkAnswers {
  /** case.supervise: the agency's case queues are this person's work. */
  supervisor: boolean;
  awaiting?: Paged<ReviewQueueItem> | undefined;
  supplements?: Paged<SupplementQueueItem> | undefined;
  arrests?: Paged<ArrestReviewQueueItem> | undefined;
  reopenRequests?: Paged<ReopenRequestQueueItem> | undefined;
  fieldContacts?: Paged<FieldContactItem> | undefined;
  returned?: Paged<ReviewQueueItem> | undefined;
  returnedArrests?: Paged<ArrestReviewQueueItem> | undefined;
  toFinish?: Paged<SupplementToFinish> | undefined;
  recentWork?: MyRecentWork | undefined;
  cases?: CaseCounts | undefined;
  incoming?: SuggestionCounts | undefined;
  nibrs?: Paged<NibrsQueueItem> | undefined;
  nibrsRejected?: Paged<NibrsSubmittedItem> | undefined;
  duplicates?: DuplicatePage | undefined;
  release?: Paged<ReleaseRequestItem> | undefined;
  /** The person's own calls that need a report, and the agency's, asked for only when they have none of their own. */
  myCalls?: Paged<CallItem> | undefined;
  agencyCalls?: Paged<CallItem> | undefined;
}

const short = (text: string | null | undefined, max = 60) => {
  const t = (text ?? '').trim();
  return t.length > max ? `${t.slice(0, max - 1).trimEnd()}…` : t;
};

const withDetail = (title: string, detail: string | null | undefined) => {
  const d = short(detail);
  return d ? `${title}: ${d}` : title;
};

const reportNumber = (i: { incidentNum?: string | null; recordNumber: number | string }) =>
  i.incidentNum?.trim() || `#${i.recordNumber}`;

const arrestNumber = (i: { arrestNum?: string | null; recordNumber: number | string }) =>
  i.arrestNum?.trim() || `#${i.recordNumber}`;

const plural = (n: number, one: string, many: string) => (n === 1 ? one : many);

function reviewCards(a: WorkAnswers): WorkCard[] {
  const cards: WorkCard[] = [];
  const awaiting = a.awaiting?.items[0];
  if (a.awaiting && awaiting)
    cards.push({
      key: 'reports-to-review',
      group: 'review',
      label: 'Reports to review',
      count: a.awaiting.totalCount,
      next: {
        lead: 'Oldest',
        text: withDetail(reportNumber(awaiting), awaiting.description),
        href: `/app/incidents/${awaiting.incidentId}`,
      },
    });
  const supplement = a.supplements?.items[0];
  if (a.supplements && supplement)
    cards.push({
      key: 'supplements-to-review',
      group: 'review',
      label: 'Supplements to review',
      count: a.supplements.totalCount,
      next: {
        lead: 'Oldest',
        text: withDetail(reportNumber(supplement), supplement.title),
        href: `/app/incidents/${supplement.incidentId}`,
      },
    });
  const arrest = a.arrests?.items[0];
  if (a.arrests && arrest)
    cards.push({
      key: 'arrests-to-review',
      group: 'review',
      label: 'Arrest reports to review',
      count: a.arrests.totalCount,
      next: { lead: 'Oldest', text: arrestNumber(arrest), href: `/app/arrests/${arrest.arrestId}` },
    });
  const reopen = a.reopenRequests?.items[0];
  if (a.reopenRequests && reopen)
    cards.push({
      key: 'reopen-requests',
      group: 'review',
      label: 'Requests to reopen a report',
      count: a.reopenRequests.totalCount,
      next: { lead: 'Oldest', text: reportNumber(reopen), href: `/app/incidents/${reopen.incidentId}` },
    });
  const contact = a.fieldContacts?.items[0];
  if (a.fieldContacts && contact)
    cards.push({
      key: 'field-contacts-to-review',
      group: 'review',
      label: 'Field contacts to review',
      count: a.fieldContacts.totalCount,
      href: '/app/field-contacts/review',
      next: {
        lead: 'Oldest',
        text: withDetail(`#${contact.recordNumber}`, contact.kind),
        href: `/app/field-contacts/${contact.id}`,
      },
    });
  return cards;
}

function recordsCards(a: WorkAnswers): WorkCard[] {
  const cards: WorkCard[] = [];
  if (a.incoming && a.incoming.open > 0)
    cards.push({
      key: 'incoming-review',
      group: 'records',
      label: 'Incoming from other systems',
      count: a.incoming.open,
      href: '/app/incoming',
      ...(a.incoming.overdue > 0 ? { alert: `${a.incoming.overdue} overdue` } : {}),
    });
  const changed = a.nibrs?.items[0];
  if (a.nibrs && changed)
    cards.push({
      key: 'nibrs-to-fix',
      group: 'records',
      label: 'NIBRS reports to send again',
      count: a.nibrs.totalCount,
      href: '/app/nibrs/queue',
      next: { lead: 'Latest', text: withDetail(changed.acceptedNumber, changed.changeSummary) },
    });
  const rejected = a.nibrsRejected?.items[0];
  if (a.nibrsRejected && rejected)
    cards.push({
      key: 'nibrs-rejected',
      group: 'records',
      label: 'NIBRS reports the state rejected',
      count: a.nibrsRejected.totalCount,
      href: '/app/nibrs/queue?queue=rejected',
      next: {
        lead: 'First',
        text: rejected.item.reportNumber
          ? withDetail(rejected.item.reportNumber, rejected.sentOn ? `sent ${formatDate(rejected.sentOn)}` : null)
          : `Record #${rejected.item.sourceRecordNumber}`,
      },
    });
  const pair = a.duplicates?.items[0];
  if (a.duplicates && pair)
    cards.push({
      key: 'duplicate-names',
      group: 'records',
      label: 'Possible duplicate names',
      count: a.duplicates.totalCount,
      href: '/app/names/duplicates',
      next: {
        lead: 'Strongest',
        text: withDetail(
          `Names #${pair.first.recordNumber} and #${pair.second.recordNumber}`,
          pair.evidence[0]?.description,
        ),
      },
    });
  const request = a.release?.items[0];
  if (a.release && request) {
    const date = request.nextDate ?? request.dueOn;
    const left = request.businessDaysLeft;
    cards.push({
      key: 'records-requests',
      group: 'records',
      label: 'Records requests open',
      count: a.release.totalCount,
      href: '/app/release',
      next: {
        lead: 'Next due',
        text: withDetail(
          request.number,
          date
            ? `${formatDate(date)}${left !== null && left !== undefined && left >= 0 ? `, ${left} business ${plural(left, 'day', 'days')} left` : ''}`
            : request.statusLabel,
        ),
        href: `/app/release/${request.id}`,
      },
      ...(request.flag === 'Overdue' ? { alert: 'Overdue' } : request.flag === 'DueSoon' ? { alert: 'Due soon' } : {}),
    });
  }
  return cards;
}

/**
 * The agency's case queues, for who supervises cases: one card, a count and a link for each queue that holds a case.
 * Six cards of one line each would push everything else down the page.
 */
function caseCards(a: WorkAnswers): WorkCard[] {
  const c = a.cases;
  if (!c || !a.supervisor) return [];
  const queue = (key: string, label: string, count: number) => ({
    key,
    count,
    label,
    href: `/app/cases?queue=${key}`,
  });
  const parts = [
    queue('approvals', 'awaiting approval', c.awaitingApproval),
    queue('screening', 'to screen', c.toScreen),
    queue('unassigned', 'unassigned', c.unassigned),
    queue('overdue', 'overdue', c.overdue),
    queue('filing', 'to file', c.toFile),
    queue('stalled', 'no recent activity', c.stalled),
  ].filter((part) => part.count > 0);
  return parts.length > 0
    ? [{ key: 'cases-waiting', group: 'cases', label: 'Cases waiting', href: '/app/cases', parts }]
    : [];
}

function yourCards(a: WorkAnswers): WorkCard[] {
  const cards: WorkCard[] = [];
  const returned = a.returned?.items[0];
  if (a.returned && returned)
    cards.push({
      key: 'reports-returned',
      group: 'yours',
      label: 'Reports returned to you',
      count: a.returned.totalCount,
      next: {
        lead: 'Latest',
        text: withDetail(reportNumber(returned), returned.returnComments),
        href: `/app/incidents/${returned.incidentId}`,
      },
    });
  const returnedArrest = a.returnedArrests?.items[0];
  if (a.returnedArrests && returnedArrest)
    cards.push({
      key: 'arrests-returned',
      group: 'yours',
      label: 'Arrest reports returned to you',
      count: a.returnedArrests.totalCount,
      next: {
        lead: 'Latest',
        text: withDetail(arrestNumber(returnedArrest), returnedArrest.returnComments),
        href: `/app/arrests/${returnedArrest.arrestId}`,
      },
    });
  const owed = a.toFinish?.items[0];
  if (a.toFinish && owed)
    cards.push({
      key: 'supplements-to-finish',
      group: 'yours',
      label: 'Supplements to finish',
      count: a.toFinish.totalCount,
      next: {
        lead: 'Oldest',
        text: withDetail(reportNumber(owed), owed.title),
        href: `/app/incidents/${owed.incidentId}`,
      },
    });
  const draft = a.recentWork?.drafts[0];
  if (a.recentWork && draft && a.recentWork.draftCount > 0)
    cards.push({
      key: 'drafts',
      group: 'yours',
      label: 'Drafts to finish',
      count: a.recentWork.draftCount,
      next: {
        lead: 'First',
        text: withDetail(draft.identifier, reviewLabel(draft.review) ?? draft.description),
        href: recordHref(draft),
      },
    });
  // The person's own calls first; with none of their own, the agency's, so the card is never empty for someone new
  // while reports are owed (the agency's are asked for only then).
  const calls = a.myCalls && a.myCalls.totalCount > 0 ? a.myCalls : a.agencyCalls;
  const mine = calls !== undefined && calls === a.myCalls;
  const call = calls?.items[0];
  if (calls && call)
    cards.push({
      key: 'calls-needing-report',
      group: mine ? 'yours' : 'agency',
      label: mine ? 'Your calls that need a report' : 'Calls that need a report',
      count: calls.totalCount,
      href: `/app/calls?need=Needed&hasReport=false${mine ? '&mine=true' : ''}`,
      next: {
        lead: 'Oldest',
        text: withDetail(
          call.callNumber,
          [call.typeClosed ?? call.typeReceived, call.address].filter(Boolean).join(', '),
        ),
        href: `/app/calls/${call.id}`,
      },
    });
  const c = a.cases;
  if (c) {
    const own = (key: string, label: string, count: number, queue: string, alert?: string): WorkCard => ({
      key: `cases-${key}`,
      group: 'yours',
      label,
      count,
      href: `/app/cases?queue=${queue}`,
      ...(alert ? { alert } : {}),
    });
    cards.push(
      ...[
        own('mine', 'Your cases', c.mine, 'mine'),
        own(
          'tasks',
          'Your open tasks',
          c.myTasks,
          'tasks',
          c.myOverdueTasks > 0 ? `${c.myOverdueTasks} overdue` : undefined,
        ),
        own('returned', 'Your requests returned', c.myReturnedRequests, 'mine'),
      ].filter((card) => (card.count ?? 0) > 0),
    );
  }
  return cards;
}

/**
 * What leads the page (HomeScreen.tsx). Someone who decides or processes other people's records (reviews, the records
 * unit's queues, the case queues) works from a desk: their queues come first. Anyone else writes their own reports:
 * starting one comes first, then their own work. It follows what the person may do, never a role's name, since each
 * agency names and builds its own roles and a person may hold several.
 */
export type Lead = 'desk' | 'field';

/** The permissions that make other people's records someone's work. */
export const deskPermissions = [
  Permissions.incidentApprove,
  Permissions.arrestApprove,
  Permissions.incidentReopen,
  Permissions.fieldContactReview,
  Permissions.caseSupervise,
  Permissions.nibrsReport,
  Permissions.nameMerge,
  Permissions.releaseRead,
  Permissions.interfaceReview,
];

export const leadOf = (can: (permission: string) => boolean): Lead => (deskPermissions.some(can) ? 'desk' : 'field');

/**
 * The cards, in the order of the work: what waits on the person's decision first at a desk, their own work first in the
 * field. The case queues' card, which is one wide line of several queues, closes the list either way.
 */
export function workCards(answers: WorkAnswers, lead: Lead): WorkCard[] {
  const others = [...reviewCards(answers), ...recordsCards(answers)];
  const yours = yourCards(answers);
  return [...(lead === 'desk' ? [...others, ...yours] : [...yours, ...others]), ...caseCards(answers)];
}
