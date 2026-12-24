// What a row of "My recent work" says and where it goes: the record's own React screen, its type in words, and a
// report's review where it waits on someone. The server sends four record types (GET /api/v1/me/recent-work).
import type { MyWorkItem } from './api';

const areas: Record<string, { path?: string; label: string }> = {
  Incident: { path: 'incidents', label: 'Incident' },
  Arrest: { path: 'arrests', label: 'Arrest' },
  Citation: { path: 'citations', label: 'Citation' },
  Name: { path: 'names', label: 'Name' },
  // The record types only "My open locks" lists. A narrative has no React screen of its own.
  Location: { path: 'locations', label: 'Location' },
  Narrative: { label: 'Narrative' },
  PropertyItem: { path: 'property', label: 'Property' },
  Vehicle: { path: 'vehicles', label: 'Vehicle' },
  ProtectionOrder: { path: 'protection-orders', label: 'Protection order' },
  Warrant: { path: 'warrants', label: 'Warrant' },
  FieldContact: { path: 'field-contacts', label: 'Field contact' },
};

/** The record's screen, by its id; home for a type this page does not know, rather than a broken link. */
export function recordHref(item: Pick<MyWorkItem, 'recordType' | 'recordId'>): string {
  const area = areas[item.recordType];
  return area?.path ? `/app/${area.path}/${item.recordId}` : '/app/';
}

/** True for a record type that has its own screen to link to. */
export function hasRecordScreen(recordType: string): boolean {
  return Boolean(areas[recordType]?.path);
}

export function recordTypeLabel(recordType: string): string {
  return areas[recordType]?.label ?? recordType;
}

/** What the user last did to it, in words; a draft started for them from a dispatch call (1G.0, D17) is not their action yet. */
export function activityLabel(activity: string): string {
  return activity === 'FromCall' ? 'Started for you from a dispatch call' : activity;
}

/** A report's review in words, where it waits on someone; null where there is nothing to say. */
export function reviewLabel(review: string | null | undefined): string | null {
  if (review === 'Returned') return 'Returned for changes';
  if (review === 'Pending') return 'Awaiting review';
  return null;
}
