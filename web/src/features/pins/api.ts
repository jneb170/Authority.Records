// Pinned (favourite) records (roadmap 5.5): the user's own bookmarks, GET/PUT/DELETE /api/v1/me/pins. The server reads each
// pin through the rules the record's own page uses, so a record the user may no longer see is simply not in the list, and
// pinning one they cannot see is refused as opening it is (a not-found).
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type PinnedRecord = components['schemas']['PinnedRecordItemDto'];

/** The record types the server pins; the values of `recordType`. */
export type PinRecordType =
  'Incident' | 'Arrest' | 'Citation' | 'Case' | 'Name' | 'Location' | 'PropertyItem' | 'Vehicle' | 'Warrant';

/** Every pin read (the list and each record's state) is under this key, so one invalidation refreshes them all. */
export const pinsKey = ['me', 'pins'] as const;

/** The user's pinned records the user may see, newest pin first. Read again whenever home is shown. */
export const myPinsQuery = queryOptions({
  queryKey: [...pinsKey, 'home'] as const,
  refetchOnMount: 'always',
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/pins', { signal })),
});

/** Whether the user pinned this record (a not-found for one they cannot see), for the pin button. */
export const pinStatusQuery = (recordType: PinRecordType, recordId: string) =>
  queryOptions({
    queryKey: [...pinsKey, recordType, recordId] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/me/pins/{recordType}/{recordId}', { signal, params: { path: { recordType, recordId } } }),
      ),
  });

export const pinRecord = (recordType: PinRecordType, recordId: string) =>
  unwrap(() => api.PUT('/api/v1/me/pins/{recordType}/{recordId}', { params: { path: { recordType, recordId } } }));

export const unpinRecord = (recordType: PinRecordType, recordId: string) =>
  unwrap(() => api.DELETE('/api/v1/me/pins/{recordType}/{recordId}', { params: { path: { recordType, recordId } } }));

const areas: Record<string, string> = {
  Incident: 'incidents',
  Arrest: 'arrests',
  Citation: 'citations',
  Case: 'cases',
  Name: 'names',
  Location: 'locations',
  PropertyItem: 'property',
  Vehicle: 'vehicles',
  Warrant: 'warrants',
  // Not pinned; a notification can lead to one (home/notices.ts).
  FieldContact: 'field-contacts',
};

/** The record's route in this app, by its id; none for a type that has no screen. */
export function recordRoute(item: Pick<PinnedRecord, 'recordType' | 'recordId'>): string | undefined {
  // No record: a notification that a connection's automatic acceptance stopped leads to the connection (home/notices.ts).
  if (item.recordType === 'InterfaceConnection') return `/admin/interfaces/connections/${item.recordId}`;
  const area = areas[item.recordType];
  return area ? `/${area}/${item.recordId}` : undefined;
}

/** The record's React screen as a link's address; none for a type that has no screen. */
export function pinnedRecordHref(item: Pick<PinnedRecord, 'recordType' | 'recordId'>): string | undefined {
  const route = recordRoute(item);
  return route && `/app${route}`;
}

/** A status code in words: "ReturnedUnserved" as "Returned unserved". */
export function statusText(status: string): string {
  const words = status.replace(/([a-z])([A-Z])/g, '$1 $2');
  return words.charAt(0) + words.slice(1).toLowerCase();
}

const labels: Record<string, string> = {
  Incident: 'Incident',
  Arrest: 'Arrest',
  Citation: 'Citation',
  Case: 'Case',
  Name: 'Name',
  Location: 'Location',
  PropertyItem: 'Property item',
  Vehicle: 'Vehicle',
  Warrant: 'Warrant',
};

export const pinnedTypeLabel = (recordType: string) => labels[recordType] ?? recordType;
