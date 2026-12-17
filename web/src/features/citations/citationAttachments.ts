// The citation as an attachment owner (components/AttachmentsSection.tsx, roadmap 1.8): who may add and remove
// (citation.write with records.write or records.delete, as AttachmentOwnerRules asks), and when the section offers its
// changes (A12): while the citation is being edited (its lock held), pending or, once issued, corrected, as its
// narratives (owner ruling, Documents/rulings/web-citations.md). A citation is under no review freeze (A3).
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { AttachmentOwner } from '../../components/AttachmentsSection';

export interface CitationAttachmentState {
  /** The user is editing the citation (its lock held), pending or corrected. */
  isEditing: boolean;
  /** The plain Modify is on offer: the empty list says to press it. */
  offersModify: boolean;
  /** The citation lock's noteActivity. */
  onActivity: () => void;
  /** The list's gate: off once the citation is deleted here (`unlessDeleted`). */
  enabled: () => boolean;
}

export function citationAttachmentOwner(
  citationId: string,
  user: CurrentUser,
  { isEditing, offersModify, onActivity, enabled }: CitationAttachmentState,
): AttachmentOwner {
  const writes = hasPermission(user, Permissions.citationWrite);
  return {
    route: 'citations',
    id: citationId,
    noun: 'citation',
    mayAdd: writes && hasPermission(user, Permissions.recordsWrite),
    mayRemove: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing,
    offersModify,
    onActivity,
    enabled,
  };
}
