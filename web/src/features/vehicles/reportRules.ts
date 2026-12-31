// What the incident's Vehicles panel offers, decided in one place from the user's permissions and the report's state.
// It mirrors the server's report status rules for vehicles (spec 1.9, D14: Draft or Open allowed; Closed allowed except
// refreshing the copy; Archived and Voided refused; nothing while the report waits for review), and an approved report
// changes only under the user's open amendment, as the People section's rules say (incidents/people.ts). The server
// still decides and refuses what it must, and a refusal is shown as it comes.
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import type { components } from '../../api/schema.gen';

/** The fixed values of an agency's vehicle roles the screens read (VehicleInvolvementRoles.cs). */
export const VehicleInvolvementRoles = { victimVehicle: 'VictimVehicle' } as const;

type Incident = Pick<components['schemas']['IncidentDto'], 'status' | 'isDeleted' | 'isVoided' | 'reviewStatus'>;

export interface VehicleReportRules {
  /** Whether a vehicle may be put on the report, and an entry's role or date changed (a role is a picklist item). */
  canLink: boolean;
  /** Whether an entry's facts may be saved. */
  canEditFacts: boolean;
  /** Whether the report's copy of the vehicle may be refreshed: Draft and Open reports only. */
  canRefresh: boolean;
  /** Whether an entry may be taken off the report. */
  canUnlink: boolean;
  /** Whether a stolen or recovered vehicle may be added as property (D24: the property requests). */
  canAddAsProperty: boolean;
  /** On an archived report only a recovery can be added as property (the property rules' exception). */
  propertyRecoveredOnly: boolean;
  /** Why nothing can change, for the user, when that is so. */
  reason: string | undefined;
}

const none: VehicleReportRules = {
  canLink: false,
  canEditFacts: false,
  canRefresh: false,
  canUnlink: false,
  canAddAsProperty: false,
  propertyRecoveredOnly: false,
  reason: undefined,
};

/** Where the report stands in its review (1.1): whether this user has an amendment open on it, and may open one. */
export interface ApprovalState {
  /** The user's open amendment on an approved report (or the lock that opens it). */
  amendmentOpen: boolean;
  /** Whether the user may press Modify, which asks why and opens the amendment. */
  canModify: boolean;
}

export function vehicleReportRules(
  incident: Incident,
  user: CurrentUser,
  approval: ApprovalState = { amendmentOpen: false, canModify: false },
): VehicleReportRules {
  // Every change of a vehicle on a report needs records.write and vehicle.read (VehicleReportRules); the panel is shown
  // only with vehicle.read.
  if (!hasPermission(user, Permissions.recordsWrite) || !hasPermission(user, Permissions.vehicleRead)) return none;
  if (incident.isDeleted) return { ...none, reason: 'This report is deleted, so its vehicles cannot change.' };
  if (incident.isVoided) return { ...none, reason: 'This report is voided, so its vehicles cannot change.' };
  if (incident.reviewStatus === 'Pending')
    return {
      ...none,
      reason: 'This report is waiting for review, so its vehicles cannot change until it is returned or approved.',
    };
  // An approved report changes only under the user's open amendment (incident.amendment.required), its vehicles and
  // property included: the review freeze exempts neither.
  if (incident.reviewStatus === 'Approved' && !approval.amendmentOpen)
    return {
      ...none,
      reason: approval.canModify
        ? 'This report is approved. To change its vehicles, press Modify and say why: the change is an amendment.'
        : 'This report is approved, so its vehicles cannot change.',
    };
  let rules: VehicleReportRules;
  switch (incident.status) {
    case 'Draft':
    case 'Open':
      rules = {
        canLink: true,
        canEditFacts: true,
        canRefresh: true,
        canUnlink: true,
        canAddAsProperty: true,
        propertyRecoveredOnly: false,
        reason: undefined,
      };
      break;
    case 'Closed':
      // A closed report keeps the copy of each vehicle it was closed with.
      rules = {
        canLink: true,
        canEditFacts: true,
        canRefresh: false,
        canUnlink: true,
        canAddAsProperty: true,
        propertyRecoveredOnly: false,
        reason: undefined,
      };
      break;
    case 'Archived':
      // Recoveries land on old reports and NIBRS wants the update (the property rules allow it); nothing else changes.
      rules = {
        ...none,
        canAddAsProperty: true,
        propertyRecoveredOnly: true,
        reason:
          'This report is archived: its vehicles cannot change, but a recovered vehicle can be added as property.',
      };
      break;
    default:
      return none;
  }
  // A stolen or recovered vehicle is a property item naming the vehicle, made and put on the report by the property
  // requests (property.read and property.write), with a role from the property roles (picklist.read).
  const mayAddProperty =
    hasPermission(user, Permissions.propertyRead) &&
    hasPermission(user, Permissions.propertyWrite) &&
    hasPermission(user, Permissions.picklistRead);
  // A role is chosen from the agency's VehicleInvolvementRole picklist: without picklist.read none can be listed.
  if (!hasPermission(user, Permissions.picklistRead))
    return {
      ...rules,
      canLink: false,
      canAddAsProperty: false,
      reason: "Your role cannot read the agency's picklists, so no role can be chosen for a vehicle here.",
    };
  return { ...rules, canAddAsProperty: rules.canAddAsProperty && mayAddProperty };
}
