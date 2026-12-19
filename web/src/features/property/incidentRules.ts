// What the incident's Property section offers, decided in one place from the user's permissions and the report's
// state. It mirrors the server's report status rules (PropertyReportRules, spec "Report status rules"); the server
// still decides and refuses what it must, and a refusal is shown as it comes.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { components } from '../../api/schema.gen';
import { isRecoveredValue } from './reportFacts';
import type { ApprovalState } from '../vehicles/reportRules';

type Incident = Pick<components['schemas']['IncidentDto'], 'status' | 'isDeleted' | 'isVoided' | 'reviewStatus'>;

export interface IncidentPropertyRules {
  /** Whether items may be put on the report. */
  canLink: boolean;
  /** On an archived report only a recovery can be added (and only its facts and date changed). */
  recoveredOnly: boolean;
  /** Whether this entry's facts may be saved. */
  canEditFacts: (roleValue: string) => boolean;
  /** Whether this entry's role or date may be changed (on an archived report: a recovery's date only). */
  canChangeRole: (roleValue: string) => boolean;
  /** Whether the report's copy of the item may be refreshed: Draft and Open reports only. */
  canRefresh: boolean;
  /** Whether an entry may be taken off the report. */
  canUnlink: boolean;
  /** Why nothing (or only a recovery) can change, for the user, when that is so. */
  reason: string | undefined;
  /**
   * Whether this entry's item may be taken into evidence (roadmap 1.11, D2): evidence.intake (which a switched-off module
   * leaves out of the session), on a report that is not voided or deleted, through an entry that says the agency has the item
   * (not a stolen or lost one). The form chooses a category from the agency's picklist, so picklist.read too. It needs
   * neither records.write nor an open report: an approved or archived report still takes in what it seized. The server also
   * refuses an item it already holds, which the section shows by the item's tag instead.
   */
  canTakeIntoEvidence: (roleValue: string) => boolean;
}

/** PropertyInvolvementRoles.DescribesItemNotHeld: a stolen (DE 14 code 7) or lost entry names an item the agency lacks. */
export const describesItemNotHeld = (roleValue: string) => roleValue === '7' || roleValue === 'LOST';

export function incidentPropertyRules(
  incident: Incident,
  user: CurrentUser,
  approval: ApprovalState = { amendmentOpen: false, canModify: false },
): IncidentPropertyRules {
  const intake =
    hasPermission(user, Permissions.evidenceIntake) &&
    hasPermission(user, Permissions.picklistRead) &&
    !incident.isDeleted &&
    !incident.isVoided
      ? (roleValue: string) => !describesItemNotHeld(roleValue)
      : () => false;
  return { ...writeRules(incident, user, approval), canTakeIntoEvidence: intake };
}

function writeRules(
  incident: Incident,
  user: CurrentUser,
  approval: ApprovalState,
): Omit<IncidentPropertyRules, 'canTakeIntoEvidence'> {
  const byStatus = rulesByStatus(incident, user, approval);
  // A role is chosen from the agency's PropertyInvolvementRole picklist: without picklist.read none can be listed, so
  // nothing that needs one (a link, a change of role or date) is offered.
  if (hasPermission(user, Permissions.picklistRead) || !(byStatus.canLink || byStatus.canChangeRole('5')))
    return byStatus;
  return {
    ...byStatus,
    canLink: false,
    canChangeRole: () => false,
    reason: [
      byStatus.reason,
      "Your role cannot read the agency's picklists, so no role can be chosen for an item here.",
    ]
      .filter(Boolean)
      .join(' '),
  };
}

function rulesByStatus(
  incident: Incident,
  user: CurrentUser,
  approval: ApprovalState,
): Omit<IncidentPropertyRules, 'canTakeIntoEvidence'> {
  // Every write to a report's property needs records.write and property.read (PropertyReportRules.EnsureCanReadProperty);
  // the section is shown only with property.read.
  const mayWrite = hasPermission(user, Permissions.recordsWrite) && hasPermission(user, Permissions.propertyRead);
  const none: Omit<IncidentPropertyRules, 'canTakeIntoEvidence'> = {
    canLink: false,
    recoveredOnly: false,
    canEditFacts: () => false,
    canChangeRole: () => false,
    canRefresh: false,
    canUnlink: false,
    reason: undefined,
  };
  if (!mayWrite) return none;
  if (incident.isDeleted) return { ...none, reason: 'This report is deleted, so its property cannot change.' };
  if (incident.isVoided) return { ...none, reason: 'This report is voided, so its property cannot change.' };
  if (incident.reviewStatus === 'Pending')
    return {
      ...none,
      reason: 'This report is waiting for review, so its property cannot change until it is returned or approved.',
    };
  // An approved report changes only under the user's open amendment, its property included: the review freeze
  // exempts neither (the same rule the vehicles follow).
  if (incident.reviewStatus === 'Approved' && !approval.amendmentOpen)
    return {
      ...none,
      reason: approval.canModify
        ? 'This report is approved. To change its property, press Modify and say why: the change is an amendment.'
        : 'This report is approved, so its property cannot change.',
    };
  switch (incident.status) {
    case 'Draft':
    case 'Open':
      return {
        ...none,
        canLink: true,
        canEditFacts: () => true,
        canChangeRole: () => true,
        canRefresh: true,
        canUnlink: true,
      };
    case 'Closed':
      // A closed report keeps the copy of each item it was closed with.
      return { ...none, canLink: true, canEditFacts: () => true, canChangeRole: () => true, canUnlink: true };
    case 'Archived':
      // Recoveries land on old reports and NIBRS wants the update; nothing is taken off.
      return {
        ...none,
        canLink: true,
        recoveredOnly: true,
        canEditFacts: isRecoveredValue,
        canChangeRole: isRecoveredValue,
        reason: 'This report is archived: only a recovery can be added, and only a recovery’s facts and date changed.',
      };
    default:
      return none;
  }
}
