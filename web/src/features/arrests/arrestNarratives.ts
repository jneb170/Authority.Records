// The arrest as a narrative owner (components/NarrativesSection.tsx): its list and add routes
// (/arrests/{id}/narratives), who may write (arrest.write with records.write or records.delete, as
// IncidentNarrativeGuard's EnsureMayWriteOwnerRecordAsync checks), and whether the arrest is in edit mode in a status
// whose narratives may change (Draft or Open: the server refuses once it is closed, archived, void or deleted).
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { NarrativeOwner } from '../../components/NarrativesSection';
import { addArrestNarrative, arrestNarrativesQuery } from './api';

export interface ArrestNarrativeState {
  /** Add, edit and delete are offered: the user is editing the arrest (its lock held) in a status that allows it. */
  isEditing: boolean;
  /** The arrest lock's noteActivity. */
  onActivity: () => void;
}

export function arrestNarrativeOwner(
  arrestId: string,
  user: CurrentUser,
  { isEditing, onActivity }: ArrestNarrativeState,
): NarrativeOwner {
  const writes = hasPermission(user, Permissions.arrestWrite);
  return {
    list: arrestNarrativesQuery(arrestId),
    add: (title, content) => addArrestNarrative(arrestId, title, content),
    mayWrite: writes && hasPermission(user, Permissions.recordsWrite),
    mayDelete: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing,
    onActivity,
    noun: 'arrest',
  };
}
