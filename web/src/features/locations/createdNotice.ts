// "Location #n created." for the record screen the new-location form opens after a save. Held in memory for that one
// navigation (never in browser storage) and read once, so a reload or a later visit does not repeat it.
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
