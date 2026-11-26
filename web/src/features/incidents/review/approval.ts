// Whether the agency requires a reviewer's approval for incident reports (ReportApprovalRequired, roadmap 1.1). The
// server decides it when a report is opened or closed (OpenIncidentHandler, Incident.Close), and a report's own
// reviewStatus cannot tell: a new draft is NotSubmitted whatever the setting says. `/agency/settings` does not carry
// the setting yet (Documents/specs/web-incidents.md, "What the API cannot do yet"), so this answers `unknown`, which
// the screen treats as the recommended default (approval required) while its words stay true in an agency that turned
// review off, and the classic view, which reads the setting, stays one link away. When the setting is in the
// settings response, read it here and nothing else changes.
import type { AgencySettings } from '../../../api/agency';

export type ApprovalPolicy = 'required' | 'off' | 'unknown';

export function incidentApproval(settings: AgencySettings): ApprovalPolicy {
  void settings;
  return 'unknown';
}

/** Whether the screen follows the approval rules: where it is required, and where the API cannot say. */
export const followsApproval = (policy: ApprovalPolicy) => policy !== 'off';
