// "Waiting for you" on the home page (Documents/specs/web-home.md): one card per queue that holds something, with how
// many wait and the one to take first, grouped by the kind of work and limited to the kinds this person's page shows
// (layout.ts): their own work always, and other people's (review, the case queues, the records unit's) where it is their
// job. What a card is built from is a read the person may already make (the review queues, the case counts, the menu's count of incoming items, and the queues of
// workQueries.ts); a queue they may not read was never asked, so it is undefined here and has no card. A queue that holds
// nothing has no card either: an empty part takes no space.
//
// A card names records by their numbers and what the queue itself says of them. It never shows a person's name: the
// screens that do apply the rules for protected names, and home does not repeat them.
import type { CaseCounts } from '../cases/api';
import { kindLabel } from '../field-contacts/labels';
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
import type { WorkArea } from './layout';
import { recordHref } from './recentWork';
import type {
  CallItem,
  DuplicatePage,
  FieldContactItem,
  NibrsQueueItem,
  NibrsSubmittedItem,
  RecordsCheckItem,
  ReleaseRequestItem,
} from './workQueries';

/**
 * Whose work a card is: what waits for the person's decision, the case queues, the records unit's queues (the page's
 * areas, layout.ts), their own, and what the agency owes that nobody has taken yet.
 */
export type WorkGroup = WorkArea | 'yours' | 'agency';

/** A list further down the page that a card opens in place (HomeScreen.tsx, `OpenedLists`): the queues with no screen of their own. */
export type QueueKey =
  'awaiting' | 'supplements' | 'arrests' | 'reopen' | 'returned' | 'sentBack' | 'toFinish' | 'returnedArrests';

/** The lists of the review queues: they stand only while the page shows that kind of work. */
export const reviewQueues: ReadonlySet<QueueKey> = new Set(['awaiting', 'supplements', 'arrests', 'reopen']);

export interface WorkCard {
  key: string;
  group: WorkGroup;
  label: string;
  /** How many wait. A card of several queues (`parts`) has no one figure: a case, or a NIBRS report, can wait in two of them. */
  count?: number;
  /** The queues of a card that gathers several, each with its own count and list ("4 to screen"). */
  parts?: { key: string; count: number; label: string; href: string }[];
  /** A card of parts that takes a line across the page, under the cards of its group. */
  wide?: boolean;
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
  /** The lists this card opens under the cards, for a queue that has no screen of its own. */
  opens?: QueueKey[];
  /**
   * What those lists hold: the rows the card's own read brought (at most ten of a queue) of how many. `what` names them where
   * the card also counts something they do not list.
   */
  lists?: { rows: number; total: number; what?: string };
  /** The card in a few words, for the one line a person's own work takes when other people's leads their page: "2 returned to you". */
  brief?: string;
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
  nibrsRejectedAfter?: Paged<NibrsSubmittedItem> | undefined;
  duplicates?: DuplicatePage | undefined;
  release?: Paged<ReleaseRequestItem> | undefined;
  /** Records' check of approved reports, where the agency has it on: the reports to check, and those sent back to this person. */
  recordsToCheck?: Paged<RecordsCheckItem> | undefined;
  recordsSentBack?: Paged<RecordsCheckItem> | undefined;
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

/** The two names of a possible duplicate by their numbers; one deleted since has none, as the queue's own screen says. */
const pairNumbers = (first: number | null | undefined, second: number | null | undefined) => {
  const known = [first, second].filter((n) => n !== null && n !== undefined).map((n) => `#${n}`);
  if (known.length === 2) return `Names ${known.join(' and ')}`;
  return known.length === 1 ? `Name ${known[0]} and a deleted name` : 'Two deleted names';
};

/** What the lists a card opens hold, all of them together. */
const listsOf = (...pages: (Paged<unknown> | undefined)[]) => ({
  rows: pages.reduce((sum, page) => sum + (page?.items.length ?? 0), 0),
  total: pages.reduce((sum, page) => sum + (page?.totalCount ?? 0), 0),
});

const plural = (n: number, one: string, many: string) => (n === 1 ? one : many);

function reviewCards(a: WorkAnswers): WorkCard[] {
  const cards: WorkCard[] = [];
  // An arrest first: a clock runs on somebody in custody.
  const arrest = a.arrests?.items[0];
  if (a.arrests && arrest)
    cards.push({
      key: 'arrests-to-review',
      group: 'review',
      label: 'Arrest reports to review',
      count: a.arrests.totalCount,
      next: { lead: 'Oldest', text: arrestNumber(arrest), href: `/app/arrests/${arrest.arrestId}` },
      opens: ['arrests'],
      lists: listsOf(a.arrests),
    });
  // Reports and supplements are one pile to a reviewer: one card, which names whichever has waited longer.
  const report = a.awaiting?.items[0];
  const supplement = a.supplements?.items[0];
  if (report || supplement) {
    const reportFirst =
      report !== undefined &&
      (supplement === undefined || (report.submittedAtUtc ?? '') <= (supplement.submittedAtUtc ?? ''));
    const reportNext = report && {
      lead: 'Oldest',
      text: withDetail(reportNumber(report), report.description),
      href: `/app/incidents/${report.incidentId}`,
    };
    const supplementNext = supplement && {
      lead: 'Oldest',
      text: withDetail(reportNumber(supplement), supplement.title),
      href: `/app/incidents/${supplement.incidentId}`,
    };
    const next = reportFirst ? reportNext : supplementNext;
    cards.push({
      key: report ? 'reports-to-review' : 'supplements-to-review',
      group: 'review',
      label:
        report && supplement
          ? 'Reports and supplements to review'
          : report
            ? 'Reports to review'
            : 'Supplements to review',
      count: (report ? (a.awaiting?.totalCount ?? 0) : 0) + (supplement ? (a.supplements?.totalCount ?? 0) : 0),
      ...(next ? { next } : {}),
      opens: [...(report ? (['awaiting'] as const) : []), ...(supplement ? (['supplements'] as const) : [])],
      lists: listsOf(report && a.awaiting, supplement && a.supplements),
    });
  }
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
        text: withDetail(`#${contact.recordNumber}`, kindLabel(contact.kind)),
        href: `/app/field-contacts/${contact.id}`,
      },
    });
  const reopen = a.reopenRequests?.items[0];
  if (a.reopenRequests && reopen)
    cards.push({
      key: 'reopen-requests',
      group: 'review',
      label: 'Requests to reopen a report',
      count: a.reopenRequests.totalCount,
      next: { lead: 'Oldest', text: reportNumber(reopen), href: `/app/incidents/${reopen.incidentId}` },
      opens: ['reopen'],
      lists: listsOf(a.reopenRequests),
    });
  return cards;
}

function recordsCards(a: WorkAnswers): WorkCard[] {
  const cards: WorkCard[] = [];
  // Records' check after approval (post-MVP item 14): first of the records unit's queues, the oldest approval first.
  const toCheck = a.recordsToCheck?.items[0];
  if (a.recordsToCheck && toCheck)
    cards.push({
      key: 'reports-for-records',
      group: 'records',
      label: 'Reports for Records to check',
      count: a.recordsToCheck.totalCount,
      href: '/app/incidents/records-check',
      next: {
        lead: 'Oldest',
        text: withDetail(reportNumber(toCheck), toCheck.description),
        href: `/app/incidents/${toCheck.incidentId}`,
      },
    });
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
  const toFix: WorkCard[] =
    a.nibrs && changed
      ? [
          {
            key: 'nibrs-to-fix',
            group: 'records',
            label: 'NIBRS reports to resubmit or delete',
            count: a.nibrs.totalCount,
            href: '/app/nibrs/queue',
            next: { lead: 'Latest', text: withDetail(changed.acceptedNumber, changed.changeSummary) },
          },
        ]
      : [];
  const rejectedCard = (
    key: string,
    label: string,
    queue: string,
    page: Paged<NibrsSubmittedItem> | undefined,
  ): WorkCard[] => {
    const rejected = page?.items[0];
    if (!page || !rejected) return [];
    return [
      {
        key,
        group: 'records',
        label,
        count: page.totalCount,
        href: `/app/nibrs/queue?queue=${queue}`,
        next: {
          lead: 'Latest',
          text: rejected.item.reportNumber
            ? withDetail(rejected.item.reportNumber, rejected.sentOn ? `sent ${formatDate(rejected.sentOn)}` : null)
            : `Record #${rejected.item.sourceRecordNumber}`,
        },
      },
    ];
  };
  const rejected = rejectedCard('nibrs-rejected', 'NIBRS reports the state rejected', 'rejected', a.nibrsRejected);
  const rejectedAfter = rejectedCard(
    'nibrs-rejected-after',
    'NIBRS reports rejected after acceptance',
    'rejectedAfter',
    a.nibrsRejectedAfter,
  );
  const nibrs = [...rejected, ...toFix, ...rejectedAfter];
  // One of the three queues holds something: its own card, which names the report. More than one: a single card with the
  // queues side by side, each opening its own list. No total: a report rejected after it was accepted and corrected since
  // waits in two of them.
  if (nibrs.length === 1) cards.push(...nibrs);
  else if (nibrs.length > 1)
    cards.push({
      key: 'nibrs-to-fix',
      group: 'records',
      label: 'NIBRS reports to fix',
      href: '/app/nibrs/queue',
      parts: [
        ...rejected.map((card) => ({ card, label: 'the state rejected' })),
        ...toFix.map((card) => ({ card, label: 'to resubmit or delete' })),
        ...rejectedAfter.map((card) => ({ card, label: 'rejected after acceptance' })),
      ].map(({ card, label }) => ({ key: card.key, count: card.count ?? 0, label, href: card.href ?? '' })),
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
        text: withDetail(pairNumbers(pair.first.recordNumber, pair.second.recordNumber), pair.evidence[0]?.description),
      },
    });
  const request = a.release?.items[0];
  if (a.release && request) {
    // The next date is the server's: a request with none (its response is recorded, or it has no clock) has nothing left to
    // meet, and its due date is then one already met.
    const date = request.nextDate;
    const left = request.businessDaysLeft;
    cards.push({
      key: 'records-requests',
      group: 'records',
      label: 'Records requests open',
      count: a.release.totalCount,
      href: '/app/release',
      next: {
        lead: date ? 'Next due' : 'First',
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
  // The one thing the records unit has to do with a case: one that is ready to go to the prosecutor.
  // (Whoever also supervises cases has it on their own line of the case queues.)
  if (a.cases && a.cases.toFile > 0 && !a.supervisor) {
    const late = a.cases.toFileInCustodyOverdue ?? 0;
    cards.push({
      key: 'cases-to-file',
      group: 'records',
      label: 'Cases ready to file',
      count: a.cases.toFile,
      href: '/app/cases?queue=filing',
      ...(late > 0 ? { alert: `${late} in custody past the deadline` } : {}),
    });
  }
  return cards;
}

/**
 * The agency's case queues, for who supervises cases. The three that hold somebody else up are a card each: a report
 * nobody has screened, a case nobody has, and an investigator's request nobody has answered. The other three are looked
 * over now and then, so they share one card that opens the Cases screen.
 */
function caseCards(a: WorkAnswers): WorkCard[] {
  const c = a.cases;
  if (!c || !a.supervisor) return [];
  const daily = (key: string, label: string, count: number): WorkCard => ({
    key: `cases-${key}`,
    group: 'cases',
    label,
    count,
    href: `/app/cases?queue=${key}`,
  });
  const late = c.toFileInCustodyOverdue ?? 0;
  const parts = [
    { key: 'overdue', count: c.overdue, label: 'overdue' },
    { key: 'stalled', count: c.stalled, label: 'no recent activity' },
    { key: 'filing', count: c.toFile, label: 'to file' },
  ]
    .filter((part) => part.count > 0)
    .map((part) => ({ ...part, href: `/app/cases?queue=${part.key}` }));
  return [
    ...[
      daily('screening', 'Cases to screen', c.toScreen),
      daily('unassigned', 'Cases with no investigator', c.unassigned),
      daily('approvals', 'Case requests to approve', c.awaitingApproval),
    ].filter((card) => (card.count ?? 0) > 0),
    ...(parts.length > 0
      ? [
          {
            key: 'cases-to-watch',
            group: 'cases' as const,
            label: 'Cases to watch',
            href: '/app/cases',
            parts,
            wide: true,
            ...(late > 0 ? { alert: `${late} to file in custody past the deadline` } : {}),
          },
        ]
      : []),
  ];
}

/** The person's own work. `inLine`: as the few words under other people's queues, where each part speaks for itself. */
function yourCards(a: WorkAnswers, inLine: boolean): WorkCard[] {
  const cards: WorkCard[] = [];
  // What came back to the person, whoever sent it: a reviewer's return of a report or an arrest report, and an approved
  // report the records unit sent back. One card when more than one holds something; each alone keeps its own name.
  const returned = a.returned?.items[0];
  const returnedArrest = a.returnedArrests?.items[0];
  const sentBack = a.recordsSentBack?.items[0];
  const back: WorkCard[] = [
    ...(a.returned && returned
      ? [
          {
            key: 'reports-returned',
            group: 'yours' as const,
            label: 'Reports returned to you',
            count: a.returned.totalCount,
            next: {
              lead: 'Latest',
              text: withDetail(reportNumber(returned), returned.returnComments),
              href: `/app/incidents/${returned.incidentId}`,
            },
            opens: ['returned' as const],
            lists: listsOf(a.returned),
          },
        ]
      : []),
    ...(a.returnedArrests && returnedArrest
      ? [
          {
            key: 'arrests-returned',
            group: 'yours' as const,
            label: 'Arrest reports returned to you',
            count: a.returnedArrests.totalCount,
            next: {
              lead: 'Latest',
              text: withDetail(arrestNumber(returnedArrest), returnedArrest.returnComments),
              href: `/app/arrests/${returnedArrest.arrestId}`,
            },
            opens: ['returnedArrests' as const],
            lists: listsOf(a.returnedArrests),
          },
        ]
      : []),
    // An approved report Records sent back for a correction: it stays approved, and the card carries Records' note.
    ...(a.recordsSentBack && sentBack
      ? [
          {
            key: 'reports-sent-back-by-records',
            group: 'yours' as const,
            label: 'Sent back by Records',
            count: a.recordsSentBack.totalCount,
            next: {
              lead: 'First',
              text: withDetail(reportNumber(sentBack), sentBack.lastNote),
              href: `/app/incidents/${sentBack.incidentId}`,
            },
            opens: ['sentBack' as const],
            lists: listsOf(a.recordsSentBack),
          },
        ]
      : []),
  ];
  const backCount = back.reduce((sum, card) => sum + (card.count ?? 0), 0);
  if (back.length === 1 && back[0]) cards.push({ ...back[0], brief: `${backCount} returned to you` });
  else if (back[0])
    cards.push({
      key: 'returned-to-you',
      group: 'yours',
      label: 'Returned to you',
      count: backCount,
      ...(back[0].next ? { next: back[0].next } : {}),
      opens: back.flatMap((card) => card.opens ?? []),
      lists: {
        rows: back.reduce((sum, card) => sum + (card.lists?.rows ?? 0), 0),
        total: backCount,
      },
      brief: `${backCount} returned to you`,
    });

  // What the person started and has not finished: their drafts and the supplements they owe. Not the reports returned to
  // them, which are above, nor one a reviewer has: neither is a draft to finish. "My recent work" lists all of them.
  const owed = a.toFinish?.items[0];
  const draft = a.recentWork?.drafts.find((d) => !d.review);
  const drafts = a.recentWork?.toFinishCount ?? 0;
  const supplements = a.toFinish && owed ? a.toFinish.totalCount : 0;
  const supplementNext = owed && {
    lead: 'Oldest',
    text: withDetail(reportNumber(owed), owed.title),
    href: `/app/incidents/${owed.incidentId}`,
  };
  const draftNext = draft && {
    lead: 'Latest',
    text: withDetail(draft.identifier, draft.description),
    href: recordHref(draft),
  };
  // One card for both. Its list is the supplements', and says so: "My recent work" lists the drafts.
  const together = drafts > 0 && supplements > 0 && !inLine;
  if (together)
    cards.push({
      key: 'drafts',
      group: 'yours',
      label: 'Drafts and supplements to finish',
      count: drafts + supplements,
      ...(supplementNext ? { next: supplementNext } : {}),
      opens: ['toFinish'],
      lists: { ...listsOf(a.toFinish), what: plural(supplements, 'supplement', 'supplements') },
    });
  if (supplements > 0 && !together)
    cards.push({
      key: 'supplements-to-finish',
      group: 'yours',
      label: 'Supplements to finish',
      count: supplements,
      ...(supplementNext ? { next: supplementNext } : {}),
      opens: ['toFinish'],
      lists: listsOf(a.toFinish),
      brief: `${supplements} ${plural(supplements, 'supplement', 'supplements')} to finish`,
    });
  if (drafts > 0 && !together)
    cards.push({
      key: 'drafts',
      group: 'yours',
      label: 'Drafts to finish',
      count: drafts,
      ...(draftNext ? { next: draftNext } : {}),
      brief: `${drafts} ${plural(drafts, 'draft', 'drafts')} to finish`,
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
      // The longest waiting first, as the card names it: the list's own order is the newest first.
      href: `/app/calls?need=Needed&hasReport=false&desc=false${mine ? '&mine=true' : ''}`,
      next: {
        lead: 'Oldest',
        text: withDetail(
          call.callNumber,
          [call.typeClosed ?? call.typeReceived, call.address].filter(Boolean).join(', '),
        ),
        href: `/app/calls/${call.id}`,
      },
      brief: `${calls.totalCount} ${plural(calls.totalCount, 'call needs', 'calls need')} a report`,
    });

  const c = a.cases;
  if (c) {
    const overdue =
      c.myOverdueTasks > 0 ? `${c.myOverdueTasks} ${plural(c.myOverdueTasks, 'task', 'tasks')} overdue` : undefined;
    // The cases and their tasks are one card: the count of cases is no news to who works them, the tasks are.
    if (c.mine > 0)
      cards.push({
        key: 'cases-mine',
        group: 'yours',
        label: 'Your cases',
        count: c.mine,
        href: '/app/cases?queue=mine',
        ...(c.myTasks > 0
          ? {
              next: {
                lead: 'Tasks',
                text: `${c.myTasks} open`,
                href: '/app/cases?queue=tasks',
              },
            }
          : {}),
        ...(overdue ? { alert: overdue } : {}),
        brief: `${c.mine} ${plural(c.mine, 'case', 'cases')}`,
      });
    // A task on a case that is somebody else's.
    else if (c.myTasks > 0)
      cards.push({
        key: 'cases-tasks',
        group: 'yours',
        label: 'Your open tasks',
        count: c.myTasks,
        href: '/app/cases?queue=tasks',
        ...(overdue ? { alert: overdue } : {}),
        brief: `${c.myTasks} open ${plural(c.myTasks, 'task', 'tasks')}`,
      });
    if (c.myReturnedRequests > 0)
      cards.push({
        key: 'cases-returned',
        group: 'yours',
        label: 'Your requests returned',
        count: c.myReturnedRequests,
        href: '/app/cases?queue=mine',
        brief: `${c.myReturnedRequests} case ${plural(c.myReturnedRequests, 'request', 'requests')} returned`,
      });
  }
  return cards;
}

/** The cards of one kind of work, under its heading where the page has more than one group. */
export interface WorkCardGroup {
  group: WorkArea | 'yours';
  cards: WorkCard[];
}

export interface HomeWork {
  /** The cards, by kind of work, in the order of the page. */
  groups: WorkCardGroup[];
  /**
   * The person's own work as one line, where other people's leads their page: a reviewer's own draft does not take a card
   * beside the shift's reports. Empty where their own work is the page, and then it is the cards of `groups`.
   */
  yours: WorkCard[];
}

const cardsOf: Readonly<Record<WorkArea, (a: WorkAnswers) => WorkCard[]>> = {
  review: reviewCards,
  cases: caseCards,
  records: recordsCards,
};

/**
 * What waits, for the kinds of work this person's page shows (layout.ts). It follows the job, never a permission alone or a
 * role's name: a queue the page leaves out was not asked for, so it is undefined in `answers` and has no card either way.
 */
export function homeWork(
  answers: WorkAnswers,
  areas: readonly WorkArea[],
  /** Whether their own work is this person's page (no other kind of work is their job). Queues they asked to see come under it. */
  ownFirst = areas.length === 0,
): HomeWork {
  const own = yourCards(answers, !ownFirst);
  // What the agency owes and nobody has taken (the calls that need a report) is nobody's own work: a reviewer has it
  // with the shift's reports, somebody whose page is their own work has it among theirs.
  const owed = own.filter((card) => card.group === 'agency');
  const yours = own.filter((card) => card.group !== 'agency');
  const others = (['review', 'cases', 'records'] as const)
    .filter((area) => areas.includes(area))
    .map((area) => ({
      group: area,
      cards: [...cardsOf[area](answers), ...(area === 'review' && !ownFirst ? owed : [])],
    }))
    .filter((g) => g.cards.length > 0);
  // Whoever works other people's records has their own as one line under them, also while those queues are empty: the
  // page keeps its shape from one day to the next.
  return ownFirst
    ? { groups: [...(own.length > 0 ? [{ group: 'yours' as const, cards: own }] : []), ...others], yours: [] }
    : { groups: others, yours };
}
