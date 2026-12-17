// How the work queue names what the API returns, and where each row opens. An incident's row opens the React incident
// at its NIBRS section (Documents/specs/web-incidents.md; classic B4), which shows the report's status and records the
// state's acceptance or deletion; a citation's opens the React citation at its NIBRS section (classic B6). The React
// arrest has no NIBRS section yet (classic B11), so its rows open the arrest's classic page, addressed by record number
// and named as its breadcrumb names it ("Arrest #10005"), at the section with the same role (id "nibrs-section" in
// ArrestNibrsSection.razor), which that page goes to once it has loaded (ArrestNibrsSection, FragmentLanding).
import type {
  NibrsQueueItem,
  NibrsQueueStatus,
  NibrsReportType,
  NibrsSourceKind,
  NibrsSubmissionAction,
  NibrsSubmissionItem,
  NibrsSubmissionOutcome,
  NibrsSubmissionStatus,
  NibrsSubmittedQueueKind,
} from './api';
import type { QueueTab } from './listSearch';

export const sourceLabels: Record<NibrsSourceKind, string> = {
  Incident: 'Incident',
  Arrest: 'Arrest',
  Citation: 'Citation',
};

const classicAreas: Record<NibrsSourceKind, string> = {
  Incident: 'incidents',
  Arrest: 'arrests',
  Citation: 'citations',
};

/** The record's classic page, naming its NIBRS section. */
export function classicHref(item: Pick<NibrsQueueItem, 'sourceKind' | 'sourceRecordNumber'>): string {
  return `/${classicAreas[item.sourceKind]}/${item.sourceRecordNumber}#nibrs-section`;
}

/** Whether a queue row opens a classic page: an arrest's, until the React arrest shows the report (classic B11). */
export function opensClassic(item: Pick<NibrsQueueItem, 'sourceKind'>): boolean {
  return item.sourceKind === 'Arrest';
}

/** Where a queue row opens: the React incident's or citation's NIBRS section, or the arrest's classic page. */
export function queueRowHref(item: Pick<NibrsQueueItem, 'sourceKind' | 'sourceId' | 'sourceRecordNumber'>): string {
  if (opensClassic(item)) return classicHref(item);
  return `/app/${item.sourceKind === 'Citation' ? 'citations' : 'incidents'}/${item.sourceId}#sec-nibrs`;
}

/** The report as records staff call it: a Group A Incident Report, or a Group B Arrest Report. */
export const reportTypeLabels: Record<NibrsReportType, string> = {
  GroupAIncident: 'Group A incident',
  GroupBArrest: 'Group B arrest',
};

/** The number the state accepted the report under: DE 2 for an incident's report, DE 41 for an arrest report. */
export const acceptedNumberLabels: Record<NibrsReportType, string> = {
  GroupAIncident: 'Incident number (DE 2)',
  GroupBArrest: 'Arrest transaction number (DE 41)',
};

export const statusLabels: Record<NibrsQueueStatus, string> = {
  ChangedSinceAcceptance: 'Changed since acceptance',
  DeletionNeeded: 'Deletion needed',
};

/** What to do with a report of each status. */
export const statusActions: Record<NibrsQueueStatus, string> = {
  ChangedSinceAcceptance: 'Resubmit',
  DeletionNeeded: 'Ask the state to delete',
};

export const tabLabels: Record<QueueTab, string> = {
  all: 'All',
  resubmit: 'To resubmit',
  delete: 'To delete',
  awaiting: 'Awaiting the state',
  rejected: 'Rejected',
  rejectedAfter: 'Rejected after acceptance',
};

/** The submission kinds the queue's last three tabs list (GET /nibrs/queue/submitted). */
export const submittedKindOf: Partial<Record<QueueTab, NibrsSubmittedQueueKind>> = {
  awaiting: 'AwaitingResponse',
  rejected: 'Rejected',
  rejectedAfter: 'RejectedAfterAcceptance',
};

/** The empty queue of each tab, for a reader who may open every incident, arrest and citation. */
export const emptyText: Record<QueueTab, string> = {
  all: 'Nothing to resubmit or delete: every report the state accepted still matches its record.',
  resubmit: 'No accepted report has changed since the state accepted it.',
  delete: 'No accepted report needs deleting at the state.',
  awaiting: 'No report sent to the state is waiting for its answer.',
  rejected: 'No report the state rejected is waiting to be corrected.',
  rejectedAfter: 'The state has passed on no error about a report it accepted.',
};

/**
 * The empty queue of each tab for a reader who may not open every record type: the server lists only the reports of
 * the types they may read, so an empty queue says nothing of the others.
 */
export const emptyTextOfReadable: Record<QueueTab, string> = {
  all: 'Nothing to resubmit or delete among the records you may open.',
  resubmit: 'No report of a record you may open has changed since the state accepted it.',
  delete: 'No report of a record you may open needs deleting at the state.',
  awaiting: 'No report of a record you may open is waiting for the state’s answer.',
  rejected: 'No report of a record you may open was rejected by the state.',
  rejectedAfter: 'The state has passed on no error about an accepted report of a record you may open.',
};

/** A status the queue does not hold, should the server ever send one, is shown as it comes. */
export const isQueueStatus = (status: string): status is NibrsQueueStatus => status in statusLabels;

// ----- Submissions (roadmap 1.15, PR 8) -------------------------------------------------------------------------------

/** A submission's status as records staff say it. */
export const submissionStatusLabels: Record<NibrsSubmissionStatus, string> = {
  Preparing: 'Preparing',
  Prepared: 'Prepared',
  Failed: 'Failed',
  Discarded: 'Discarded',
  Sent: 'Sent',
  Withdrawn: 'Withdrawn',
  Closed: 'Closed',
};

/** The badge tint of each status (the status pairs tokens.test.ts checks); the words carry the meaning. */
export const submissionStatusTone: Record<NibrsSubmissionStatus, 'draft' | 'open' | 'closed' | 'archived' | 'voided'> =
  {
    Preparing: 'draft',
    Prepared: 'draft',
    Failed: 'voided',
    Discarded: 'archived',
    Sent: 'open',
    Withdrawn: 'archived',
    Closed: 'closed',
  };

/** What an item does in the file. */
export const submissionActionLabels: Record<NibrsSubmissionAction, string> = {
  Report: 'New report',
  Replace: 'Replacement',
  Delete: 'Delete',
  ZeroReport: 'Zero report',
};

/** An item's outcome at the state; None is an item not sent (held, or the submission not sent yet). */
export const outcomeLabels: Record<NibrsSubmissionOutcome, string> = {
  None: 'Not sent',
  Pending: 'Awaiting the state',
  Accepted: 'Accepted',
  AcceptedWithWarnings: 'Accepted with warnings',
  Rejected: 'Rejected',
  Withdrawn: 'Withdrawn',
  Resolved: 'Resolved',
};

/** The outcomes a clerk records by hand (RecordNibrsItemOutcomeRequest: any other is a 400). */
export const manualOutcomes = ['Accepted', 'AcceptedWithWarnings', 'Rejected', 'Resolved'] as const;
export type ManualOutcome = (typeof manualOutcomes)[number];

/**
 * The outcomes the server takes by hand from an item's outcome now (RecordNibrsSubmissionOutcomeHandler,
 * NibrsSubmission.RecordOutcome and ResolveRejection): one awaiting the state takes any answer; an accepted one can be
 * accepted again (which records the acceptance on the report if it did not reach it) or still be rejected (an error the
 * state passes on after accepting it, D15); a rejected or resolved one can be rejected again to add error numbers not
 * kept yet (a 056 entered on a second try, for the state's copy), and a rejected one marked resolved. Anything else is
 * refused (outcome-recorded), so it is not offered.
 */
export function manualOutcomesFrom(outcome: NibrsSubmissionOutcome): ManualOutcome[] {
  switch (outcome) {
    case 'Pending':
      return ['Accepted', 'AcceptedWithWarnings', 'Rejected'];
    case 'Accepted':
      return ['Accepted', 'Rejected'];
    case 'AcceptedWithWarnings':
      return ['AcceptedWithWarnings', 'Rejected'];
    case 'Rejected':
      return ['Rejected', 'Resolved'];
    case 'Resolved':
      return ['Rejected'];
    default:
      return [];
  }
}

/** The state's errors that say it already holds a report under this number (RecordNibrsStateCopyCommand). */
export const duplicateErrors = ['056', '759'] as const;

/** "November 2026", from a submission's or the API's year and month (1 to 12), in English as the rest of the app. */
export function monthName(year: number, month: number): string {
  return new Date(Date.UTC(year, month - 1, 1)).toLocaleDateString('en-US', {
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC',
  });
}

/** "2026-11", the API's month key. */
export const monthKey = (year: number, month: number) => `${year}-${String(month).padStart(2, '0')}`;

/** Reads "2026-11" into its year and month; undefined for anything else. */
export function parseMonthKey(key: string | null | undefined): { year: number; month: number } | undefined {
  const m = /^(\d{4})-(\d{2})$/.exec(key ?? '');
  if (!m) return undefined;
  const year = Number(m[1]);
  const month = Number(m[2]);
  return month >= 1 && month <= 12 ? { year, month } : undefined;
}

/** The months from `first` to `last` ("YYYY-MM" each), newest first; none when `first` is after `last`. */
export function monthsBetween(first: string, last: string): string[] {
  const from = parseMonthKey(first);
  const to = parseMonthKey(last);
  if (!from || !to) return [];
  const months: string[] = [];
  for (
    let y = to.year, m = to.month;
    y > from.year || (y === from.year && m >= from.month);
    m === 1 ? (y--, (m = 12)) : m--
  )
    months.push(monthKey(y, m));
  return months;
}

/**
 * An arrest's classic page, at its NIBRS section, where its report shows until the React arrest has one (classic B11);
 * none for the zero report. An incident's and a citation's item links its React screen instead (NibrsSubmissionScreen).
 */
export function itemHref(item: Pick<NibrsSubmissionItem, 'sourceKind' | 'sourceRecordNumber'>): string | undefined {
  return item.sourceKind && item.sourceRecordNumber !== null
    ? classicHref({ sourceKind: item.sourceKind, sourceRecordNumber: item.sourceRecordNumber })
    : undefined;
}

/** "Incident #10005", or "Zero report" for the item that names no record. */
export function itemName(item: Pick<NibrsSubmissionItem, 'sourceKind' | 'sourceRecordNumber' | 'action'>): string {
  return item.sourceKind && item.sourceRecordNumber !== null
    ? `${sourceLabels[item.sourceKind]} #${item.sourceRecordNumber}`
    : submissionActionLabels[item.action];
}
