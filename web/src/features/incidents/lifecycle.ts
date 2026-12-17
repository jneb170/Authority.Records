// The incident's lifecycle actions (Documents/specs/web-incidents.md, "Lifecycle"): which the bar offers, in what
// order, and what each asks first. The offers mirror the removed classic IncidentDetails.razor (Open, Close and Delete
// while editing; Reopen, Archive and Void in read mode), so nothing the classic page hid appears here. The server decides the rest
// (Close also needs linked arrests finalized and citations issued, no narrative being edited, no other user's lock)
// and its refusal is shown as it words it. When the API answers allowed actions with their reasons, the bar takes
// them from there and this list keeps only the order and the wording. Report approval (1.1) adds its own actions to
// the list (Submit, Withdraw) and removes Open where review is required.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { Incident } from './api';
import type { ReviewGates } from './review/approval';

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
 * action (it shows the lock and the takeover instead). `gates` are what opening and closing need, from the report's
 * review (review/approval.ts); undefined, the recommended default holds.
 */
export function lifecycleActions(
  incident: Incident,
  user: CurrentUser,
  editing: boolean,
  heldByOther = false,
  gates?: ReviewGates,
): LifecycleAction[] {
  const may = (permission: string) => hasPermission(user, permission);
  if (incident.isDeleted) return may(Permissions.incidentDelete) ? [action('restore')] : [];
  if (incident.isVoided) return [];
  if (heldByOther && !editing) return [];
  const list: LifecycleAction[] = [];
  const s = incident.status;
  // Report approval (1.1): the server says per report whether opening or closing needs a reviewer's approval first
  // (review/approval.ts, #285); where it does, Submit is the review slot's (review/ReviewSlot.tsx), never Open or
  // Close here. Until the review answers, a draft offers no Open (the recommended default requires approval) and an
  // open report offers Close only once approved or opened without review. Nothing changes while a report waits for
  // review.
  if (incident.reviewStatus === 'Pending') editing = false;
  if (editing) {
    if (s === 'Draft' && gates && !gates.openNeedsApproval && may(Permissions.incidentWrite)) list.push(action('open'));
    if (s === 'Open' && closeAllowed(incident, gates) && may(Permissions.incidentWrite)) list.push(action('close'));
    if (s === 'Draft' && may(Permissions.incidentDelete)) list.push(action('delete'));
  } else {
    if (s === 'Closed' && may(Permissions.incidentReopen)) list.push(action('reopen'));
    // Not while a request to reopen it waits (1.1 PR 8): it is decided first, as the archive command says.
    if (s === 'Closed' && may(Permissions.incidentArchive) && !gates?.reopenRequestWaiting)
      list.push(action('archive'));
    if (['Open', 'Closed', 'Archived'].includes(s) && may(Permissions.incidentVoid)) list.push(action('void'));
  }
  return list;
}

/** Close needs no approval first: as the server says, or, before it answers, once approved or opened without review. */
function closeAllowed(incident: Incident, gates: ReviewGates | undefined): boolean {
  if (gates) return !gates.closeNeedsApproval;
  return incident.reviewStatus === 'NotRequired' || incident.reviewStatus === 'Approved';
}

/**
 * What the readiness list checks the report for, in its heading ("Before you …"): the next step the bar or the review
 * slot offers. Where approval comes first, the required fields are checked when the report is submitted for review,
 * which the slot offers in read mode only, so while editing the step says to save and release first (the review
 * slot's own wording). Before the review answers, the heading names both steps.
 */
export function readinessStep(incident: Incident, gates?: ReviewGates, editing = false): string {
  const draft = incident.status === 'Draft';
  const own = draft ? 'open this report' : 'close this report';
  if (!gates) {
    if (!draft && closeAllowed(incident, gates)) return own;
    return `${own} or submit it for review`;
  }
  const needsApproval = draft ? gates.openNeedsApproval : gates.closeNeedsApproval;
  if (!needsApproval) return own;
  return editing ? 'save and release this report, then submit it for review' : 'submit this report for review';
}
