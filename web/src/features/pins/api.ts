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

/** The record's React screen, by its id; none for a type that has no screen. */
export function pinnedRecordHref(item: Pick<PinnedRecord, 'recordType' | 'recordId'>): string | undefined {
  const area: Record<string, string> = {
    Incident: 'incidents',
    Arrest: 'arrests',
    Citation: 'citations',
    Case: 'cases',
    Name: 'names',
    Location: 'locations',
    PropertyItem: 'property',
    Vehicle: 'vehicles',
    Warrant: 'warrants',
  };
  const path = area[item.recordType];
  return path ? `/app/${path}/${item.recordId}` : undefined;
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
