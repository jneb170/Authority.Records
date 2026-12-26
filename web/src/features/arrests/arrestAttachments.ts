// The arrest as an attachment owner (components/AttachmentsSection.tsx, roadmap 1.8): who may add and remove
// (arrest.write with records.write or records.delete, as AttachmentOwnerRules asks), and when the section offers its
// changes (A12): while the arrest is in Modify (its lock held) in a status whose files may change (Draft or Open). The
// server refuses once it is closed, archived, void or deleted, and while it waits for review (A3).
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { AttachmentOwner } from '../../components/AttachmentsSection';

export interface ArrestAttachmentState {
  /** The user is editing the arrest (its lock held) in a status that allows it. */
  isEditing: boolean;
  /** Modify is on offer: the empty list says to press it. */
  offersModify: boolean;
  /** The arrest lock's noteActivity. */
  onActivity: () => void;
  /** The list's gate: off once the arrest is deleted here (`unlessDeleted`). */
  enabled: () => boolean;
}

export function arrestAttachmentOwner(
  arrestId: string,
  user: CurrentUser,
  { isEditing, offersModify, onActivity, enabled }: ArrestAttachmentState,
): AttachmentOwner {
  const writes = hasPermission(user, Permissions.arrestWrite);
  return {
    route: 'arrests',
    id: arrestId,
    noun: 'arrest',
    mayAdd: writes && hasPermission(user, Permissions.recordsWrite),
    mayRemove: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing,
    offersModify,
    onActivity,
    enabled,
    // The filings of its report's case say how many files it has, and the officer certifies by that.
    alsoInvalidates: [['cases', 'detail']],
  };
}
