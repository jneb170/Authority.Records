// Test data for the case screens: a case row and a case page as the API answers them, with the defaults of a new,
// unassigned case, so a test sets only what it is about.
import type { CaseCounts, CaseDetail, CaseFilings, CaseListItem } from './api';

export function caseRow(over: Partial<CaseListItem> = {}): CaseListItem {
  return {
    id: 'c1',
    incidentId: 'i1',
    incidentRecordNumber: 41,
    incidentNum: '26-004101',
    incidentSummary: 'Burglary of a garage',
    incidentOccurredOn: '2026-11-20T15:00:00',
    status: 'Unassigned',
    primaryInvestigatorUserId: null,
    primaryInvestigatorName: null,
    assignedUnitId: null,
    assignedUnitName: null,
    disposition: null,
    openedAtUtc: '2026-11-20T16:00:00',
    assignedAtUtc: null,
    statusChangedAtUtc: '2026-11-20T16:00:00',
    closedAtUtc: null,
    ageDays: 7,
    daysInStatus: 7,
    lastActivityAtUtc: null,
    daysSinceActivity: null,
    isStalled: false,
    lastSupplementAtUtc: null,
    openTaskCount: 0,
    nextTaskDueOn: null,
    hasOverdueTask: false,
    supplementDueOn: null,
    isSupplementOverdue: false,
    ...over,
  } as CaseListItem;
}

export function counts(over: Partial<CaseCounts> = {}): CaseCounts {
  return {
    mine: 0,
    unassigned: 0,
    open: 0,
    suspended: 0,
    closed: 0,
    stalled: 0,
    stalledAfterDays: 30,
    overdue: 0,
    myTasks: 0,
    myOverdueTasks: 0,
    supplementIntervalDays: 0,
    toScreen: 0,
    solvabilityWeighted: false,
    awaitingApproval: 0,
    myReturnedRequests: 0,
    toFile: 0,
    toFileInCustodyOverdue: 0,
    inCustodyFilingDays: 0,
    ...over,
  } as CaseCounts;
}

export function caseDetail(over: Partial<CaseDetail> = {}, summary: Partial<CaseListItem> = {}): CaseDetail {
  return {
    summary: caseRow(summary),
    dispositionReason: null,
    incidentHasLinkedArrest: false,
    history: [
      {
        onUtc: '2026-11-20T16:00:00',
        kind: 'Status',
        title: 'Case opened',
        detail: null,
        reason: null,
        byUserId: 'u0',
        byName: 'Pat Records',
      },
    ],
    activities: [],
    stalledAfterDays: 30,
    tasks: [],
    supplementIntervalDays: 0,
    today: '2026-11-27',
    screening: null,
    solvability: null,
    approval: { pending: null, returned: null, selfApprovalAllowed: false },
    ...over,
  } as CaseDetail;
}

export function filings(over: Partial<CaseFilings> = {}): CaseFilings {
  return {
    caseId: 'c1',
    canStartFiling: false,
    checklistBlocks: false,
    inCustodyDays: 0,
    disclosableCount: 0,
    withheldFileCount: 0,
    filings: [],
    defendants: [],
    arrests: [],
    offices: [],
    checklistItems: [],
    ...over,
  } as CaseFilings;
}
