// How the work queue names what the API returns, and where each row opens. The React incident's NIBRS section
// (Documents/specs/web-incidents.md, PR 6) does not record the state's answer yet, and the React arrest and citation
// pages have no NIBRS section, so a row opens its record's classic page,
// addressed by record number and named as its breadcrumb names it ("Incident #10005"). The link names the section that
// shows the report's status and records the state's acceptance or deletion (id "nibrs-section" in
// IncidentNibrsSection.razor and ArrestNibrsSection.razor), as the case page's link does. The arrest and citation pages
// go to it once it has loaded (ArrestNibrsSection, FragmentLanding); the incident page does not yet, so it opens at its top.
import type { NibrsQueueItem, NibrsQueueStatus, NibrsReportType, NibrsSourceKind } from './api';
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
};

/** The empty queue of each tab, for a reader who may open every incident, arrest and citation. */
export const emptyText: Record<QueueTab, string> = {
  all: 'Nothing to resubmit or delete: every report the state accepted still matches its record.',
  resubmit: 'No accepted report has changed since the state accepted it.',
  delete: 'No accepted report needs deleting at the state.',
};

/**
 * The empty queue of each tab for a reader who may not open every record type: the server lists only the reports of
 * the types they may read, so an empty queue says nothing of the others.
 */
export const emptyTextOfReadable: Record<QueueTab, string> = {
  all: 'Nothing to resubmit or delete among the records you may open.',
  resubmit: 'No report of a record you may open has changed since the state accepted it.',
  delete: 'No report of a record you may open needs deleting at the state.',
};

/** A status the queue does not hold, should the server ever send one, is shown as it comes. */
export const isQueueStatus = (status: string): status is NibrsQueueStatus => status in statusLabels;
