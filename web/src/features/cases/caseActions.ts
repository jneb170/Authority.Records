// Which steps the case page offers the signed-in user now, on the classic page's rules (CaseDetails.razor,
// AvailableActions and the Can… properties, 2026-11-27) with each route's permission added (Documents/specs/web-cases.md,
// "Steps"). The rules only decide what is offered: the server checks every one again, with the agency's settings,
// and its refusal is shown as it words it. Kept in one tested function until the API says what is allowed (gap 4).
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { CaseDetail } from './api';
import { workingStatuses } from './caseCodes';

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
    if (mayDecide && (!clears || hasPermission(user, Permissions.incidentClear))) steps.add('approve');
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
