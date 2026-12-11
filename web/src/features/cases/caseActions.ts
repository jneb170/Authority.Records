// Which steps the case page offers the signed-in user now, on the removed classic page's rules (CaseDetails.razor,
// AvailableActions and the Can… properties, 2026-11-27) with each route's permission added (Documents/specs/web-cases.md,
// "Steps"). The rules only decide what is offered: the server checks every one again, with the agency's settings,
// and its refusal is shown as it words it. Kept in one tested function until the API says what is allowed (gap 4).
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { CaseDetail } from './api';
import { clearedExceptionally, workingStatuses } from './caseCodes';

/** The steps, in the classic toolbar's order. */
export const caseStepOrder = [
  'approve',
  'returnRequest',
  'withdraw',
  'screenIn',
  'screenOut',
  'logActivity',
  'assignTask',
  'assign',
  'changeStatus',
  'unassign',
  'suspend',
  'close',
  'reopen',
] as const;
export type CaseStep = (typeof caseStepOrder)[number];

export interface CaseRoles {
  /** case.supervise: screens, assigns, approves, reopens. */
  isSupervisor: boolean;
  /** case.work: the routes that work a case (log, tasks, status, suspend, close, requests, withdraw). */
  works: boolean;
  /** The signed-in user is the case's primary investigator. */
  isPrimary: boolean;
  /**
   * The user suspends and closes by asking a supervisor: they work the case and the agency does not let investigators
   * approve their own, supervisor or not (the domain refuses the one-step form with case.approve.own-case).
   */
  mustAsk: boolean;
}

export function caseRoles(user: CurrentUser, detail: CaseDetail): CaseRoles {
  const isPrimary = detail.summary.primaryInvestigatorUserId === user.userId;
  return {
    isSupervisor: hasPermission(user, Permissions.caseSupervise),
    works: hasPermission(user, Permissions.caseWork),
    isPrimary,
    mustAsk: isPrimary && detail.approval?.selfApprovalAllowed !== true,
  };
}

/** The steps offered now, in the toolbar's order. */
export function caseSteps(user: CurrentUser, detail: CaseDetail): CaseStep[] {
  const { isSupervisor, works, isPrimary } = caseRoles(user, detail);
  const s = detail.summary;
  const status = s.status;
  const working = (workingStatuses as readonly string[]).includes(status);
  const open = status !== 'Suspended' && status !== 'Closed';
  const pending = detail.approval?.pending ?? undefined;
  const selfApproval = detail.approval?.selfApprovalAllowed === true;
  const screening = s.awaitingScreening === true;
  const handles = isSupervisor || isPrimary;

  const steps = new Set<CaseStep>();
  if (pending && isSupervisor) {
    // Separation of duties: neither the case's investigator nor whoever asked, unless the agency allows self-approval.
    // A request that carries an exceptional clearance also needs incident.clear (ApproveCaseClosureCommand).
    const mayDecide = selfApproval || (!isPrimary && pending.requestedByUserId !== user.userId);
    const clears = Boolean(pending.exceptionalClearanceCode);
    // The clearance changes the incident, refused to a reader who sees only the case (incidentHidden); "Cleared by
    // arrest" turns on the incident's arrests, refused to one who cannot read them (EnsureMayChooseClearedByArrest).
    if (mayDecide && (!clears || mayClearIncident(user, detail)) && !approvalNeedsArrests(user, pending))
      steps.add('approve');
    // Returning is refused only to whoever asked (Case.ReturnClosure).
    if (pending.requestedByUserId !== user.userId) steps.add('returnRequest');
  }
  if (pending && works && (pending.requestedByUserId === user.userId || isPrimary)) steps.add('withdraw');
  if (isSupervisor && screening) {
    steps.add('screenIn');
    steps.add('screenOut');
  }
  if (works && status !== 'Closed' && handles) steps.add('logActivity');
  if (works && open && handles) steps.add('assignTask');
  // While the case waits for screening, Screen in does the assigning.
  if (isSupervisor && open && !screening) steps.add('assign');
  if (works && working && handles) steps.add('changeStatus');
  if (isSupervisor && working) steps.add('unassign');
  if (works && !pending && working && handles) steps.add('suspend');
  if (works && !pending && status !== 'Closed' && handles) steps.add('close');
  if (isSupervisor && !open) steps.add('reopen');
  return caseStepOrder.filter((x) => steps.has(x));
}

/** What the case page knows of its incident that decides whether its exceptional clearance may still change. */
export interface IncidentState {
  status: string;
  isVoided?: boolean | undefined;
  isDeleted?: boolean | undefined;
}

/**
 * A closure asked for as "Cleared by arrest", which a supervisor who cannot read arrests may not approve: whether it
 * were accepted would tell them an arrest is linked (CaseCommandSupport.EnsureMayChooseClearedByArrest). They can still
 * return it.
 */
export const approvalNeedsArrests = (user: CurrentUser, pending: { kind: string; disposition: string }) =>
  pending.kind === 'Close' && pending.disposition === 'ClearedByArrest' && !hasPermission(user, Permissions.arrestRead);

/**
 * The incident's exceptional clearance may still change: not voided, deleted or archived, as the server requires of a
 * closure that clears it and of a request that asks to (Incident.EnsureClearanceMayChange).
 */
export const clearanceMayChange = (incident: IncidentState) =>
  !incident.isVoided && !incident.isDeleted && incident.status !== 'Voided' && incident.status !== 'Archived';

/** incident.clear, on an incident the reader sees: closing as cleared exceptionally in one step, or approving it. */
export const mayClearIncident = (user: CurrentUser, detail: CaseDetail) =>
  hasPermission(user, Permissions.incidentClear) && !detail.incidentHidden;

/**
 * "Cleared by exceptional means" on the Close step (CaseClosureChoices.For, the classic close form): on an incident the
 * page has read and whose clearance may still change, for a user who may clear it (incident.clear) or who is the
 * case's primary investigator, who asks and a holder approves. Never for a reader who sees the case only through its
 * unit: the clearance changes the incident, which the server refuses them (CaseVisibility.EnsureIncidentSeenAsync).
 * The server checks each again (CloseCaseHandler, RequestCaseClosureHandler), with the arrests and the agency's date.
 */
export function offersExceptionalClearance(
  user: CurrentUser,
  detail: CaseDetail,
  incident: IncidentState | undefined,
): boolean {
  if (!incident || detail.incidentHidden || !clearanceMayChange(incident)) return false;
  return mayClearIncident(user, detail) || caseRoles(user, detail).isPrimary;
}

/**
 * The closure goes to a supervisor as a request (CaseClosureChoices.AsksForApproval): when the agency has the
 * investigator ask (`mustAsk`), and for "cleared by exceptional means" by a user who may not clear the incident.
 */
export const closureAsks = (mustAsk: boolean, disposition: string, canClear: boolean) =>
  mustAsk || (disposition === clearedExceptionally && !canClear);

type Task = CaseDetail['tasks'][number];
type Activity = CaseDetail['activities'][number];

/** Done: an open task, for its assignee, the primary investigator or a supervisor (CaseDetails.razor, CanDoTask). */
export function canDoTask(user: CurrentUser, detail: CaseDetail, task: Task): boolean {
  const { isSupervisor, works, isPrimary } = caseRoles(user, detail);
  return works && task.status === 'Open' && (isSupervisor || isPrimary || task.assigneeUserId === user.userId);
}

/** Change and cancel: an open task, for whoever assigned it, the primary investigator or a supervisor (CanManageTask). */
export function canManageTask(user: CurrentUser, detail: CaseDetail, task: Task): boolean {
  const { isSupervisor, works, isPrimary } = caseRoles(user, detail);
  return works && task.status === 'Open' && (isSupervisor || isPrimary || task.assignedByUserId === user.userId);
}

/** Strike: an entry not struck yet, for its author or a supervisor (CanStrike). */
export function canStrike(user: CurrentUser, detail: CaseDetail, activity: Activity): boolean {
  const { isSupervisor, works } = caseRoles(user, detail);
  return works && !activity.isStruck && (isSupervisor || activity.performedByUserId === user.userId);
}

/** Record or change the factors: on a case not closed, for the reporting officer, the investigator or a supervisor. */
export function canAssessSolvability(user: CurrentUser, detail: CaseDetail): boolean {
  const { isSupervisor, works, isPrimary } = caseRoles(user, detail);
  const reporter = detail.solvability?.reportedByUserId === user.userId;
  return works && detail.summary.status !== 'Closed' && (isSupervisor || isPrimary || reporter);
}
