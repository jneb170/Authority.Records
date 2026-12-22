// The shared index's records as attachment owners (components/AttachmentsSection.tsx, roadmap 1.8 PR 6b): a name, a
// location, a property item and a vehicle follow one rule (AttachmentOwnerRules, D6 and D11), so they share one adapter.
// Their files are the agency's own papers about the record, not a change to it: they need the record's write permission
// and no lock, so they are offered outside Modify too, except while another user holds the lock, when the server refuses
// them (409 `record.locked`).
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import type { AttachmentOwner } from './AttachmentsSection';

const kinds = {
  names: { noun: 'name', write: Permissions.nameWrite },
  locations: { noun: 'location', write: Permissions.locationWrite },
  property: { noun: 'property item', write: Permissions.propertyWrite },
  vehicles: { noun: 'vehicle', write: Permissions.vehicleWrite },
} as const;

export interface IndexAttachmentState {
  /** Another user, of any agency, holds the record's lock: its files wait until they are done. */
  heldByOther: boolean;
  /** The record lock's noteActivity: a long upload must not let the user's own Modify lapse. */
  onActivity: () => void;
  /** The list's gate, asked when a fetch is decided: off once the record is deleted here (`unlessDeleted`). */
  enabled?: () => boolean;
}

export function indexAttachmentOwner(
  route: keyof typeof kinds,
  id: string,
  user: CurrentUser,
  { heldByOther, onActivity, enabled }: IndexAttachmentState,
): AttachmentOwner {
  const { noun, write } = kinds[route];
  const writes = hasPermission(user, write);
  return {
    route,
    id,
    noun,
    sharedIndex: true,
    // A protected victim's name shows no files, and no sign of any, to a user who may not see the victim's name (D12 b).
    leavesFilesOut: route === 'names',
    mayAdd: writes && hasPermission(user, Permissions.recordsWrite),
    mayRemove: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing: !heldByOther,
    onActivity,
    ...(enabled && { enabled }),
  };
}
