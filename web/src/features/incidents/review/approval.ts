// The report's review (GET /incidents/{id}/review, roadmap 1.1) as the editor reads it. `reviewGates` says what
// opening and closing need, from the rules the open and close commands refuse by; the lifecycle bar and the readiness
// heading follow it, and until it answers they follow the recommended default (approval required). `incidentApproval`
// is whether the agency requires approval now, for the banners (StateBanners), which a report's own reviewStatus cannot
// tell: a new draft is NotSubmitted whatever the setting says.
import type { Incident, IncidentReview } from '../api';

export type ApprovalPolicy = 'required' | 'off' | 'unknown';

export function incidentApproval(review: IncidentReview | undefined): ApprovalPolicy {
  if (!review) return 'unknown';
  return review.approvalRequired ? 'required' : 'off';
}

/**
 * What opening and closing this report need (#285): the review read's `actions.openNeedsApproval` and
 * `actions.closeNeedsApproval`, from the aggregate's own OpenNeedsApproval and CloseNeedsApproval that the open and
 * close commands refuse by, so the bar cannot disagree with them. Both false where the agency does not review the
 * report's type; `closeNeedsApproval` is also true while a review is pending. Undefined until the review answers, and
 * while it describes another state of the report than the record on screen (an action has changed the record and the
 * review is still being read again, or that read failed): the gates then follow the recommended default.
 */
export interface ReviewGates {
  openNeedsApproval: boolean;
  closeNeedsApproval: boolean;
  /**
   * A request to reopen the closed report waits for a decision (1.1 PR 8): the archive command refuses it
   * (`incident.reopen-request.pending`), so the bar offers no Archive until the request is decided.
   */
  reopenRequestWaiting?: boolean;
}

export function reviewGates(
  review: IncidentReview | undefined,
  incident: Pick<Incident, 'reviewStatus'>,
): ReviewGates | undefined {
  if (!review || review.reviewStatus !== incident.reviewStatus) return undefined;
  return {
    openNeedsApproval: review.actions.openNeedsApproval,
    closeNeedsApproval: review.actions.closeNeedsApproval,
    reopenRequestWaiting: !!review.pendingReopenRequestId,
  };
}
