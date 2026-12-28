// The incident report as a narrative owner (components/NarrativesSection.tsx): its list and add routes
// (/incidents/{id}/narratives), who may write (incident.write with records.write or records.delete, as
// IncidentNarrativeGuard checks), whether the report is in edit mode with its narratives section open, and its
// readiness list, which counts narratives with text. Outside that, the report's supplements (post-MVP item 3,
// Documents/specs/supplements-from-the-incident.md): written here by those the agency's choice admits, as the report's
// review says (actions.canWriteSupplement), without the report's lock.
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { NarrativeOwner } from '../../components/NarrativesSection';
import { narrativeKindValues } from '../../components/NarrativeKind';
import { addNarrative, addSupplement, incidentKeys, narrativesQuery } from './api';
import { recordsCheckKeys } from './review/recordsCheckApi';

export interface IncidentNarrativeState {
  /**
   * Add, edit and delete are offered: the user is editing the report (its lock held) and its narratives section is
   * open in its state (`editing && editability.sections.narratives`).
   */
  isEditing: boolean;
  /** The report lock's noteActivity. */
  onActivity: () => void;
  /** The list's gate, asked when a fetch is decided: off once the report is deleted (`unlessDeleted`). */
  enabled?: () => boolean;
  /** Modify is on offer and would open the narratives: the empty list says to press it. */
  offersModify: boolean;
  /**
   * The NIBRS offense codes of the report, which pick the agency's narrative templates offered on a new narrative (roadmap
   * 2.4). Undefined while they are not known (not read yet, or a failed read): no templates are offered then.
   */
  offenseCodes?: readonly string[];
}

export function incidentNarrativeOwner(
  incidentId: string,
  user: CurrentUser,
  { isEditing, onActivity, enabled, offersModify, offenseCodes }: IncidentNarrativeState,
): NarrativeOwner {
  const writes = hasPermission(user, Permissions.incidentWrite);
  return {
    list: narrativesQuery(incidentId),
    add: (title, content, kindId) => addNarrative(incidentId, title, content, kindId),
    startKind: narrativeKindValues.report,
    // Its case's filings say what the prosecutor has not received, and a supplement changes where Records' check stands.
    alsoInvalidates: [incidentKeys.readiness(incidentId), recordsCheckKeys.one(incidentId), ['cases', 'detail']],
    mayWrite: writes && hasPermission(user, Permissions.recordsWrite),
    mayDelete: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing,
    onActivity,
    noun: 'report',
    enabled,
    offersModify,
    offenseCodes,
  };
}

/**
 * The report's supplements as a narrative owner: offered when the report's own narratives are not open for editing and
 * the server says this user may write a supplement on it now (the review's `actions.canWriteSupplement`: the report open
 * or closed, and the agency's SupplementWriting choice admits them). A supplement is saved by itself under its own lock,
 * so the report's lock is not needed. Its writer edits only the supplements they wrote (until submitted or approved, which
 * the card shows), and nobody deletes one here (IncidentNarrativeGuard).
 */
export function incidentSupplementOwner(
  incidentId: string,
  user: CurrentUser,
  { onActivity, enabled }: Pick<IncidentNarrativeState, 'onActivity' | 'enabled'>,
): NarrativeOwner {
  return {
    list: narrativesQuery(incidentId),
    add: (title, content, kindId) => addSupplement(incidentId, title, content, kindId),
    startKind: narrativeKindValues.followUp,
    // A supplement is activity on the report's case too: its clock, the queues, and what the prosecutor has not received.
    // It also returns the report to Records, where the agency has them check approved reports.
    alsoInvalidates: [
      incidentKeys.readiness(incidentId),
      recordsCheckKeys.one(incidentId),
      ['cases', 'detail'],
      ['cases', 'by-incident'],
    ],
    mayWrite: hasPermission(user, Permissions.recordsWrite),
    mayDelete: false,
    isEditing: true,
    onActivity,
    noun: 'report',
    enabled,
    offersModify: false,
    canEditItem: (n) => n.isSupplement && n.createdBy === user.userId,
    addLabel: 'Write supplement',
    defaultTitle: 'Supplement',
  };
}
