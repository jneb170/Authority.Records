// The citation as a narrative owner (components/NarrativesSection.tsx): its list and add routes
// (/citations/{id}/narratives), who may write (citation.write with records.write or records.delete, as
// IncidentNarrativeGuard's EnsureMayWriteOwnerRecordAsync checks), and whether the citation is being edited. A citation
// stays a Draft record once issued, so the server takes a change to an issued citation's narratives too: they are
// offered while it is corrected (owner ruling, Documents/rulings/web-citations.md), saved at once with no correction
// reason, and the correction warning says so.
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { NarrativeOwner } from '../../components/NarrativesSection';
import { addCitationNarrative, citationNarrativesQuery } from './api';

export interface CitationNarrativeState {
  /** Add, edit and delete are offered: the user is editing the citation (its lock held), pending or corrected. */
  isEditing: boolean;
  /** The citation lock's noteActivity. */
  onActivity: () => void;
  /** The list's gate, asked when a fetch is decided: off once the citation is deleted in this tab (`unlessDeleted`). */
  enabled: () => boolean;
  /**
   * The plain Modify is on offer: the empty list says to press it. Not on an issued citation, whose action is "Correct
   * issued citation…".
   */
  offersModify: boolean;
}

export function citationNarrativeOwner(
  citationId: string,
  user: CurrentUser,
  { isEditing, onActivity, enabled, offersModify }: CitationNarrativeState,
): NarrativeOwner {
  const writes = hasPermission(user, Permissions.citationWrite);
  return {
    list: citationNarrativesQuery(citationId),
    add: (title, content, kindId) => addCitationNarrative(citationId, title, content, kindId),
    mayWrite: writes && hasPermission(user, Permissions.recordsWrite),
    mayDelete: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing,
    onActivity,
    noun: 'citation',
    enabled,
    offersModify,
  };
}
