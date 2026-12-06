// The incident report as a narrative owner (components/NarrativesSection.tsx): its list and add routes
// (/incidents/{id}/narratives), who may write (incident.write with records.write or records.delete, as
// IncidentNarrativeGuard checks), whether the report is in edit mode with its narratives section open, and its
// readiness list, which counts narratives with text.
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { NarrativeOwner } from '../../components/NarrativesSection';
import { addNarrative, incidentKeys, narrativesQuery } from './api';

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
    add: (title, content) => addNarrative(incidentId, title, content),
    alsoInvalidates: [incidentKeys.readiness(incidentId)],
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
