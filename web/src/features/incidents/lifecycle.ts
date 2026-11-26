// The incident's lifecycle actions (Documents/specs/web-incidents.md, "Lifecycle"): which the bar offers, in what
// order, and what each asks first. The offers mirror IncidentDetails.razor (Open, Close and Delete while editing;
// Reopen, Archive and Void in read mode), so nothing the classic page hides appears here. The server decides the rest
// (Close also needs linked arrests finalized and citations issued, no narrative being edited, no other user's lock)
// and its refusal is shown as it words it. When the API answers allowed actions with their reasons, the bar takes
// them from there and this list keeps only the order and the wording. Report approval (1.1) adds its own actions to
// the list (Submit, Withdraw) and removes Open where review is required.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { Incident } from './api';
import { followsApproval, type ApprovalPolicy } from './review/approval';

export type LifecycleActionId = 'open' | 'close' | 'archive' | 'reopen' | 'void' | 'delete' | 'restore';

export interface LifecycleAction {
  id: LifecycleActionId;
  label: string;
  /** What the server is asked: a transition route, the delete or the restore. */
  request: LifecycleActionId;
  /** The dialog's question and its explanation. */
  confirmTitle: string;
  confirmBody: string;
  confirmLabel: string;
  /** Asks for a reason (required, at most `reasonMax` characters). */
  needsReason: boolean;
  /** Changes nothing the record cannot get back: no confirmation needed (Restore). */
  skipConfirm?: boolean;
  /** Refused by the server until the agency's required fields are present (GET /readiness). */
  needsReadiness: boolean;
  /** Danger styling for the confirm button. */
  destructive: boolean;
  /** What the success message says. */
  done: string;
}

/** The domain's limit on a void or reopen reason (Incident.cs). */
export const reasonMax = 500;

const catalogue: Record<LifecycleActionId, Omit<LifecycleAction, 'id' | 'request'>> = {
  open: {
    label: 'Open report',
    confirmTitle: 'Open this report?',
    confirmBody:
      'It becomes part of the record: it can no longer be deleted, only voided by someone who may void reports. ' +
      'Where your agency opens a case with each report, opening it starts the case.',
    confirmLabel: 'Open report',
    needsReason: false,
    needsReadiness: true,
    destructive: false,
    done: 'Report opened.',
  },
  close: {
    label: 'Close report',
    confirmTitle: 'Close this report?',
    confirmBody:
      'Closing finalises it: its details and narratives become read only. Follow-up goes in supplements on the case ' +
      'page, and reopening it needs the permission to reopen reports.',
    confirmLabel: 'Close report',
    needsReason: false,
    needsReadiness: true,
    destructive: false,
    done: 'Report closed.',
  },
  archive: {
    label: 'Archive',
    confirmTitle: 'Archive this report?',
    confirmBody: "Archived reports are final: they can't be reopened or changed, and they leave the incidents list.",
    confirmLabel: 'Archive',
    needsReason: false,
    needsReadiness: false,
    destructive: true,
    done: 'Report archived.',
  },
  reopen: {
    label: 'Reopen',
    confirmTitle: 'Reopen this report?',
    confirmBody: 'It goes back to Open so it can be changed. Say why; the reason is kept on the report.',
    confirmLabel: 'Reopen',
    needsReason: true,
    needsReadiness: false,
    destructive: false,
    done: 'Report reopened.',
  },
  void: {
    label: 'Void',
    confirmTitle: 'Void this report?',
    confirmBody: "Voiding can't be undone. The report stays on file, marked void, with your reason.",
    confirmLabel: 'Void report',
    needsReason: true,
    needsReadiness: false,
    destructive: true,
    done: 'Report voided.',
  },
  delete: {
    label: 'Delete draft',
    confirmTitle: 'Delete this draft?',
    confirmBody: 'A draft is not part of the record yet. It can be restored afterwards.',
    confirmLabel: 'Delete draft',
    needsReason: false,
    needsReadiness: false,
    destructive: true,
    done: 'Draft deleted.',
  },
  restore: {
    label: 'Restore',
    confirmTitle: 'Restore this report?',
    confirmBody: '',
    confirmLabel: 'Restore',
    needsReason: false,
    skipConfirm: true,
    needsReadiness: false,
    destructive: false,
    done: 'Report restored.',
  },
};

const action = (id: LifecycleActionId): LifecycleAction => ({ id, request: id, ...catalogue[id] });

/**
 * The actions the bar offers for this record, user and mode, in the page's order. `editing` is whether this user holds
 * the lock and is editing; `heldByOther` is whether another user holds it, when the classic page offers no status
 * action (it shows the lock and the takeover instead). `approval` is whether the agency requires report approval
 * (review/approval.ts).
 */
export function lifecycleActions(
  incident: Incident,
  user: CurrentUser,
  editing: boolean,
  heldByOther = false,
  approval: ApprovalPolicy = 'unknown',
): LifecycleAction[] {
  const may = (permission: string) => hasPermission(user, permission);
  if (incident.isDeleted) return may(Permissions.incidentDelete) ? [action('restore')] : [];
  if (incident.isVoided) return [];
  if (heldByOther && !editing) return [];
  const list: LifecycleAction[] = [];
  const s = incident.status;
  // Report approval (1.1): where the agency requires it, a draft is opened by a reviewer's approval, never directly
  // (OpenIncidentHandler refuses `incident.review.required` for every draft), and a report that awaits approval again
  // (reopened, returned, amended) closes only once approved (Incident.Close). Where review is off, both follow the
  // record's status alone. Nothing changes while a report waits for review, whatever the setting. The review actions
  // themselves are the approval screens' (review/ReviewSlot.tsx).
  const review = incident.reviewStatus;
  const reviewed = followsApproval(approval);
  if (review === 'Pending') editing = false;
  if (editing) {
    if (s === 'Draft' && !reviewed && may(Permissions.incidentWrite)) list.push(action('open'));
    if (
      s === 'Open' &&
      (!reviewed || review === 'NotRequired' || review === 'Approved') &&
      may(Permissions.incidentWrite)
    )
      list.push(action('close'));
    if (s === 'Draft' && may(Permissions.incidentDelete)) list.push(action('delete'));
  } else {
    if (s === 'Closed' && may(Permissions.incidentReopen)) list.push(action('reopen'));
    if (s === 'Closed' && may(Permissions.incidentArchive)) list.push(action('archive'));
    if (['Open', 'Closed', 'Archived'].includes(s) && may(Permissions.incidentVoid)) list.push(action('void'));
  }
  return list;
}

/**
 * What the readiness list checks the report for, in its heading ("Before you …"): the next step the bar or the review
 * offers. Where the agency requires approval, the required fields are checked when the report is submitted for review;
 * where the API cannot say whether it does, the heading names both steps.
 */
export function readinessStep(incident: Incident, approval: ApprovalPolicy = 'unknown'): string {
  const own = incident.status === 'Draft' ? 'open' : 'close';
  const settled =
    approval === 'off' ||
    (incident.status === 'Open' && (incident.reviewStatus === 'NotRequired' || incident.reviewStatus === 'Approved'));
  if (settled) return `${own} this report`;
  if (approval === 'required') return 'submit this report for review';
  return `${own} this report or submit it for review`;
}
