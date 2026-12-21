// A name's profile over /api/v1 (Modules.Records.UI/Api/NameProfileApiEndpoints.cs): the repeating detail (aliases,
// other dates of birth, identifiers, scars, marks and tattoos, addresses, e-mail addresses, employers) and the dated
// description. Each change is its own request, made while the user holds the name's lock (the server refuses one under
// another user's lock); each answers the profile read back, which goes straight into the cache.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';

type Schemas = components['schemas'];
export type NameProfile = Schemas['NameProfileDto'];
export type Provenance = Schemas['NameDetailProvenanceDto'];
export type NameAlias = Schemas['NameAliasDto'];
export type NameOtherDateOfBirth = Schemas['NameAdditionalDateOfBirthDto'];
export type NameIdentifier = Schemas['NameIdentifierDto'];
export type NameScarMarkTattoo = Schemas['NameScarMarkTattooDto'];
export type NameAddress = Schemas['NameAddressDto'];
export type NameEmail = Schemas['NameEmailDto'];
export type NameEmployer = Schemas['NameEmployerDto'];
export type NameDescriptorEntry = Schemas['NameDescriptorEntryDto'];
export type NameOrganizationRole = Schemas['NameOrganizationRoleDto'];

export type AliasRequest = Schemas['NameAliasRequest'];
export type DateOfBirthRequest = Schemas['NameDateOfBirthRequest'];
export type IdentifierRequest = Schemas['NameIdentifierRequest'];
export type ScarMarkTattooRequest = Schemas['NameScarMarkTattooRequest'];
export type AddressRequest = Schemas['NameAddressRequest'];
export type EmailRequest = Schemas['NameEmailRequest'];
export type EmployerRequest = Schemas['NameEmployerRequest'];
export type DescriptorsRequest = Schemas['NameDescriptorsRequest'];

/** The picklists the profile's details use (PicklistTypes in Modules.Records.Domain). */
export const ProfilePicklists = {
  aliasType: 'AliasType',
  identifierType: 'NameIdentifierType',
  smtType: 'ScarMarkTattooType',
  smtLocation: 'ScarMarkTattooLocation',
  addressType: 'NameAddressType',
} as const;

/** Under `names`, so every change to the name (`nameKeys.all`) reads it again too. */
export const nameProfileKey = (nameId: string) => ['names', 'profile', nameId] as const;

export const nameProfileQuery = (nameId: string) =>
  queryOptions({
    queryKey: nameProfileKey(nameId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/{id}/profile', { signal, params: { path: { id: nameId } } })),
  });

/** The kinds of detail, by their route (and NameProfileItemKinds on the server). */
export type ProfileKind =
  'aliases' | 'dates-of-birth' | 'identifiers' | 'scars-marks-tattoos' | 'addresses' | 'emails' | 'employers';

interface Bodies {
  aliases: AliasRequest;
  'dates-of-birth': DateOfBirthRequest;
  identifiers: IdentifierRequest;
  'scars-marks-tattoos': ScarMarkTattooRequest;
  addresses: AddressRequest;
  emails: EmailRequest;
  employers: EmployerRequest;
}

type Saved = Schemas['NameProfileItemResponse'];

/**
 * Adds a detail (no `itemId`) or corrects one. Answers the detail's id and the profile read back; adding one the name
 * already has answers that one's id.
 */
export function saveProfileItem<K extends ProfileKind>(
  nameId: string,
  kind: K,
  itemId: string | undefined,
  body: Bodies[K],
): Promise<Saved> {
  // One route per kind: written out, so each body is checked against its own contract.
  const add = { params: { path: { id: nameId } } };
  const change = { params: { path: { id: nameId, itemId: itemId ?? '' } } };
  const b = body as never;
  switch (kind) {
    case 'aliases':
      return itemId
        ? unwrap(() => api.PUT('/api/v1/names/{id}/aliases/{itemId}', { ...change, body: b }))
        : unwrap(() => api.POST('/api/v1/names/{id}/aliases', { ...add, body: b }));
    case 'dates-of-birth':
      return itemId
        ? unwrap(() => api.PUT('/api/v1/names/{id}/dates-of-birth/{itemId}', { ...change, body: b }))
        : unwrap(() => api.POST('/api/v1/names/{id}/dates-of-birth', { ...add, body: b }));
    case 'identifiers':
      return itemId
        ? unwrap(() => api.PUT('/api/v1/names/{id}/identifiers/{itemId}', { ...change, body: b }))
        : unwrap(() => api.POST('/api/v1/names/{id}/identifiers', { ...add, body: b }));
    case 'scars-marks-tattoos':
      return itemId
        ? unwrap(() => api.PUT('/api/v1/names/{id}/scars-marks-tattoos/{itemId}', { ...change, body: b }))
        : unwrap(() => api.POST('/api/v1/names/{id}/scars-marks-tattoos', { ...add, body: b }));
    case 'addresses':
      return itemId
        ? unwrap(() => api.PUT('/api/v1/names/{id}/addresses/{itemId}', { ...change, body: b }))
        : unwrap(() => api.POST('/api/v1/names/{id}/addresses', { ...add, body: b }));
    case 'emails':
      return itemId
        ? unwrap(() => api.PUT('/api/v1/names/{id}/emails/{itemId}', { ...change, body: b }))
        : unwrap(() => api.POST('/api/v1/names/{id}/emails', { ...add, body: b }));
    default:
      return itemId
        ? unwrap(() => api.PUT('/api/v1/names/{id}/employers/{itemId}', { ...change, body: b }))
        : unwrap(() => api.POST('/api/v1/names/{id}/employers', { ...add, body: b }));
  }
}

/** Removes a detail: the server keeps it in the name's history as removed, with who removed it. */
export function removeProfileItem(nameId: string, kind: ProfileKind, itemId: string): Promise<unknown> {
  const init = { params: { path: { id: nameId, itemId } } };
  switch (kind) {
    case 'aliases':
      return unwrap(() => api.DELETE('/api/v1/names/{id}/aliases/{itemId}', init));
    case 'dates-of-birth':
      return unwrap(() => api.DELETE('/api/v1/names/{id}/dates-of-birth/{itemId}', init));
    case 'identifiers':
      return unwrap(() => api.DELETE('/api/v1/names/{id}/identifiers/{itemId}', init));
    case 'scars-marks-tattoos':
      return unwrap(() => api.DELETE('/api/v1/names/{id}/scars-marks-tattoos/{itemId}', init));
    case 'addresses':
      return unwrap(() => api.DELETE('/api/v1/names/{id}/addresses/{itemId}', init));
    case 'emails':
      return unwrap(() => api.DELETE('/api/v1/names/{id}/emails/{itemId}', init));
    default:
      return unwrap(() => api.DELETE('/api/v1/names/{id}/employers/{itemId}', init));
  }
}

/**
 * Records the description as of a date. The newest entry becomes the name's current description (its height, weight,
 * hair, eyes and skin tone), so the name itself changes; an older date is kept as history only.
 */
export const recordDescriptors = (nameId: string, body: DescriptorsRequest) =>
  unwrap(() => api.PUT('/api/v1/names/{id}/descriptors', { params: { path: { id: nameId } }, body }));
