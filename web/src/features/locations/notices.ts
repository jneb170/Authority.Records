// One-time notices carried across a navigation: "Location #n created." for the record the new-location form opens,
// and "Location #n deleted." (with Undo) for the list a delete returns to. Held in memory for that one navigation
// (never in browser storage) and read once, so a reload or a later visit does not repeat them.
const notices = new Map<string, number>();

export function setCreatedNotice(locationId: string, recordNumber: number) {
  notices.set(locationId, recordNumber);
}

/** The record number created for this location just before, once. */
export function takeCreatedNotice(locationId: string): number | undefined {
  const n = notices.get(locationId);
  notices.delete(locationId);
  return n;
}

export interface DeletedNotice {
  id: string;
  recordNumber: number;
}

let deleted: DeletedNotice | undefined;

export function setDeletedNotice(notice: DeletedNotice) {
  deleted = notice;
}

/** The location just deleted, once. */
export function takeDeletedNotice(): DeletedNotice | undefined {
  const n = deleted;
  deleted = undefined;
  return n;
}
