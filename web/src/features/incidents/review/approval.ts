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

/** Whether the screen follows the approval rules: where it is required, and until the review says. */
export const followsApproval = (policy: ApprovalPolicy) => policy !== 'off';
