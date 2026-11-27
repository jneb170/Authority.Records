// Whether the agency requires a reviewer's approval for incident reports now (ReportApprovalRequired, roadmap 1.1).
// The server decides it when a report is opened or closed (OpenIncidentHandler, Incident.Close), and a report's own
// reviewStatus cannot tell: a new draft is NotSubmitted whatever the setting says. The report's review
// (GET /incidents/{id}/review) answers it as `approvalRequired`. Until that answer is in (or when it fails) the policy
// is `unknown`, which the screen treats as the recommended default, approval required, so it never offers Open on a
// draft the server would refuse.
import type { IncidentReview } from '../api';

export type ApprovalPolicy = 'required' | 'off' | 'unknown';

export function incidentApproval(review: IncidentReview | undefined): ApprovalPolicy {
  if (!review) return 'unknown';
  return review.approvalRequired ? 'required' : 'off';
}

/**
 * What opening and closing this report need (#285): the review read's `actions.openNeedsApproval` and
 * `actions.closeNeedsApproval`, from the aggregate's own OpenNeedsApproval and CloseNeedsApproval that the open and
 * close commands refuse by, so the bar cannot disagree with them. Both false where the agency does not review the
 * report's type; `closeNeedsApproval` is also true while a review is pending. Undefined until the review answers.
 */
export interface ReviewGates {
  openNeedsApproval: boolean;
  closeNeedsApproval: boolean;
}

export function reviewGates(review: IncidentReview | undefined): ReviewGates | undefined {
  if (!review) return undefined;
  return {
    openNeedsApproval: review.actions.openNeedsApproval,
    closeNeedsApproval: review.actions.closeNeedsApproval,
  };
}
