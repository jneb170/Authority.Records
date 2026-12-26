// The incident report as an attachment owner (components/AttachmentsSection.tsx, roadmap 1.8): who may add and remove
// (incident.write with records.write or records.delete, as AttachmentOwnerRules asks), and when the section offers its
// changes (A12): while the report is in Modify (its lock held, and on an approved report the amendment open), as its
// narratives. The server refuses a change to a closed, archived, void or deleted report, and one waiting for review
// (incident.review.pending, A3), in its own words.
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { AttachmentOwner } from '../../components/AttachmentsSection';

export interface IncidentAttachmentState {
  /** The user is editing the report (its lock held) in a state whose files may change. */
  isEditing: boolean;
  /** Modify is on offer: the empty list says to press it. */
  offersModify: boolean;
  /** The report lock's noteActivity. */
  onActivity: () => void;
  /** The list's gate, asked when a fetch is decided: off once the report is deleted (`unlessDeleted`). */
  enabled: () => boolean;
}

export function incidentAttachmentOwner(
  incidentId: string,
  user: CurrentUser,
  { isEditing, offersModify, onActivity, enabled }: IncidentAttachmentState,
): AttachmentOwner {
  const writes = hasPermission(user, Permissions.incidentWrite);
  return {
    route: 'incidents',
    id: incidentId,
    noun: 'report',
    mayAdd: writes && hasPermission(user, Permissions.recordsWrite),
    mayRemove: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing,
    offersModify,
    onActivity,
    enabled,
    // The report's files go to the prosecutor with its case's filings (roadmap 1.8, D26): the case page says which are still to go.
    alsoInvalidates: [['cases', 'detail']],
  };
}
