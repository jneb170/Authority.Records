// An organization's people over /api/v1 (roadmap 1.13, D11 to D15): its contacts and the names whose employer it is
// (GET /names/{id}/people, the only read of its contacts, A3), the contact roles with their fixed labels, and the
// contact's add, correct, remove and review, each under the organization's lock rules as every detail of a name.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';

type Schemas = components['schemas'];
export type OrganizationPerson = Schemas['OrganizationPersonDto'];
export type OrganizationPeoplePage = Schemas['PagedResultOfOrganizationPersonDto'];
export type OrganizationContactRole = Schemas['OrganizationContactRoleDto'];
export type ContactRequest = Schemas['NameOrganizationContactRequest'];

/** What a people row is (OrganizationPersonKinds on the server). */
export const PersonKinds = { contact: 'Contact', employee: 'Employee' } as const;

/** The page size of the people list: one page holds every contact of nearly any organization. */
export const peoplePageSize = 50;

/** Under `names`, so every change to a name (`nameKeys.all`) reads it again too. */
export const organizationPeopleKey = (nameId: string) => ['names', 'people', nameId] as const;

export const organizationPeopleQuery = (nameId: string, page: number, pageSize = peoplePageSize) =>
  queryOptions({
    queryKey: [...organizationPeopleKey(nameId), page, pageSize] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/names/{id}/people', {
          signal,
          params: { path: { id: nameId }, query: { page, pageSize } },
        }),
      ),
  });

/** The roles and the organization types that may hold each: fixed, the same in every agency, so read once. */
export const contactRolesQuery = queryOptions({
  queryKey: ['organization-contact-roles'],
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/names/organization-contact-roles', { signal })),
  staleTime: Infinity,
});

/** Whether an organization of `organizationType` (null: not recorded) may hold a contact in `role` (D12). */
export const roleAllowed = (role: OrganizationContactRole, organizationType: string | null | undefined) =>
  !role.organizationTypes ||
  (!!organizationType && role.organizationTypes.some((t) => t.toLowerCase() === organizationType.toLowerCase()));

/** Adds a contact (no `itemId`) or corrects one; answers the row's id. */
export function saveContact(nameId: string, itemId: string | undefined, body: ContactRequest) {
  return itemId
    ? unwrap(() => api.PUT('/api/v1/names/{id}/contacts/{itemId}', { params: { path: { id: nameId, itemId } }, body }))
    : unwrap(() => api.POST('/api/v1/names/{id}/contacts', { params: { path: { id: nameId } }, body }));
}

/** Removes a contact entered in error: the server keeps it in the name's history, with who removed it. */
export const removeContact = (nameId: string, itemId: string) =>
  unwrap(() => api.DELETE('/api/v1/names/{id}/contacts/{itemId}', { params: { path: { id: nameId, itemId } } }));

/** Marks a contact reviewed today (D13). */
export const reviewContact = (nameId: string, itemId: string) =>
  unwrap(() => api.POST('/api/v1/names/{id}/contacts/{itemId}/review', { params: { path: { id: nameId, itemId } } }));

/** "Last, First Middle" for a person, the name alone for an organization. */
export function personText(p: {
  lastOrBusinessName: string;
  firstName?: string | null | undefined;
  middleName?: string | null | undefined;
}) {
  if (!p.firstName) return p.lastOrBusinessName;
  return `${p.lastOrBusinessName}, ${p.firstName}${p.middleName ? ` ${p.middleName}` : ''}`;
}
