// The fields an agency adds to its incident reports, for the administrator who shapes them (roadmap 4.11;
// Modules.Records.UI/Api/AddedFieldApiEndpoints.cs). Their definitions alone, never an answer. All need admin.config, and
// answer 404 `added-fields.unavailable` for an agency that cannot add fields yet.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { AddedFieldKind } from '../../components/AddedFieldInput';

export type { AddedFieldKind };
export type AddedField = components['schemas']['AddedFieldDto'];
export type AddedFields = components['schemas']['AddedFieldsDto'];
export type AddedFieldRole = components['schemas']['AddedFieldRoleDto'];
export type SaveAddedFieldRequest = components['schemas']['SaveAddedFieldRequest'];

/** The refusals this page acts on. */
export const addedFieldCodes = {
  /** 404: the agency cannot add fields yet. */
  unavailable: 'added-fields.unavailable',
  /** 422: the report has a field of that name; its detail says which and where. Saved once `confirmBuiltInName` says so. */
  builtInName: 'added-field.built-in-name',
} as const;

export const addedFieldsQuery = queryOptions({
  queryKey: ['added-fields', 'admin'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/admin/added-fields', { signal })),
});

export const createAddedField = (body: SaveAddedFieldRequest) =>
  unwrap(() => api.POST('/api/v1/admin/added-fields', { body }));

export const updateAddedField = (id: string, body: SaveAddedFieldRequest) =>
  unwrap(() => api.PUT('/api/v1/admin/added-fields/{id}', { params: { path: { id } }, body }));

/** `edition` is the one looked at: somebody else's change since then refuses the switch. */
export const setAddedFieldActive = (field: AddedField, isActive: boolean) =>
  unwrap(() =>
    api.PUT('/api/v1/admin/added-fields/{id}/active', {
      params: { path: { id: field.id } },
      body: { isActive, edition: field.edition },
    }),
  );

export const setAddedFieldOrder = (fieldIds: string[]) =>
  unwrap(() => api.PUT('/api/v1/admin/added-fields/order', { body: { fieldIds } }));

export const deleteAddedField = (field: AddedField) =>
  unwrap(() =>
    api.DELETE('/api/v1/admin/added-fields/{id}', {
      params: { path: { id: field.id }, query: { edition: field.edition } },
    }),
  );

/** What a report would make of an answer: the form it is kept in, or what is wrong with it. Kept nowhere. */
export const checkAddedFieldValue = (kind: AddedFieldKind, value: string) =>
  unwrap(() => api.POST('/api/v1/admin/added-fields/check', { body: { kind, value } }));
