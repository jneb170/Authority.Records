// What a row of "My recent work" says and where it goes: the record's own React screen, its type in words, and a
// report's review where it waits on someone. The server sends four record types (GET /api/v1/me/recent-work).
import type { MyWorkItem } from './api';

const areas: Record<string, { path: string; label: string }> = {
  Incident: { path: 'incidents', label: 'Incident' },
  Arrest: { path: 'arrests', label: 'Arrest' },
  Citation: { path: 'citations', label: 'Citation' },
  Name: { path: 'names', label: 'Name' },
};

/** The record's screen, by its id; home for a type this page does not know, rather than a broken link. */
export function recordHref(item: Pick<MyWorkItem, 'recordType' | 'recordId'>): string {
  const area = areas[item.recordType];
  return area ? `/app/${area.path}/${item.recordId}` : '/app/';
}

export function recordTypeLabel(recordType: string): string {
  return areas[recordType]?.label ?? recordType;
}

/** A report's review in words, where it waits on someone; null where there is nothing to say. */
export function reviewLabel(review: string | null | undefined): string | null {
  if (review === 'Returned') return 'Returned for changes';
  if (review === 'Pending') return 'Awaiting review';
  return null;
}
