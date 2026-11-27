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
}

export function incidentNarrativeOwner(
  incidentId: string,
  user: CurrentUser,
  { isEditing, onActivity }: IncidentNarrativeState,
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
  };
}
