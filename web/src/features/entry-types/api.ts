// An agency's "What happened?" list, for the administrator who manages it (roadmap 4.13, entry by type, E1 to E3 and E6;
// Modules.Records.UI/Api/EntryTypeApiEndpoints.cs). All need admin.picklists. Every change names the copy it was made from: a
// type's `edition` on a save and on a switch, the list's `orderEdition` on a reorder. The officer's own read of the list
// (`/entry-types/for-entry`) belongs to the entry page (PR 10a), not to this screen.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type EntryTypeList = components['schemas']['EntryTypeListDto'];
export type EntryType = components['schemas']['EntryTypeDto'];
export type EntryPattern = components['schemas']['EntryPatternDto'];
export type EntryTypeCharge = components['schemas']['EntryTypeChargeDto'];
export type EntryTypeChargeStatus = components['schemas']['EntryTypeChargeStatus'];
export type SaveEntryTypeRequest = components['schemas']['SaveEntryTypeRequest'];

export const entryTypesRoot = ['entry-types'] as const;

/** Every type of the agency, switched-off ones too, in its order, with what a type on each pattern may choose. */
export const entryTypesQuery = queryOptions({
  queryKey: [...entryTypesRoot, 'admin'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/entry-types', { signal })),
});

/** The server's refusals of a type (422), each shown on the field it is about. */
export const entryTypeCodes = {
  name: 'entry-type.name',
  hint: 'entry-type.hint',
  group: 'entry-type.group',
  pattern: 'entry-type.pattern',
  patternFixed: 'entry-type.pattern-fixed',
  kind: 'entry-type.kind',
  parts: 'entry-type.parts',
  charges: 'entry-type.charges',
  tooManyActive: 'entry-type.too-many-active',
} as const;

export const createEntryType = (body: SaveEntryTypeRequest) => unwrap(() => api.POST('/api/v1/entry-types', { body }));

export const updateEntryType = (id: string, body: SaveEntryTypeRequest) =>
  unwrap(() => api.PUT('/api/v1/entry-types/{id}', { params: { path: { id } }, body }));

export const setEntryTypeActive = (type: Pick<EntryType, 'id' | 'edition'>, isActive: boolean) =>
  unwrap(() =>
    api.PUT('/api/v1/entry-types/{id}/active', {
      params: { path: { id: type.id } },
      body: { isActive, edition: type.edition },
    }),
  );

/** Every type once, on or off, in the new order, with the order the list was read in. */
export const setEntryTypeOrder = (ids: string[], orderEdition: string) =>
  unwrap(() => api.PUT('/api/v1/entry-types/order', { body: { ids, orderEdition } }));
