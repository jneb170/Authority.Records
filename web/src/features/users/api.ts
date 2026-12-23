// User administration for the Users screen (classic B1b), over classic B1a's routes (Modules.Records.UI/Api/UserApiEndpoints.cs,
// admin.users): the users the administrator manages, a page at a time; what the form offers; and the changes. Every rule
// (the agency boundary, own roles, giving only what one holds, account takeover, the demo accounts, one's own password and
// authenticator app, the agency's separation of duties) is the server's, and a refusal comes back as a problem the screen shows as it comes.
//
// A create and a password reset answer the temporary password once (roadmap 1.5, D14). They are plain calls, never a
// TanStack mutation or query, whose caches would keep the answer: the screen holds the password in its own state until the
// administrator presses Done, and nowhere else (no cache, URL, storage or log).
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type ManagedUser = components['schemas']['ManagedUserDto'];
export type UserOptions = components['schemas']['UserAdministrationOptionsDto'];
export type UserAgencyOption = components['schemas']['UserAgencyOptionDto'];
export type UserRoleOption = components['schemas']['UserRoleOptionDto'];
export type CreateUserRequest = components['schemas']['CreateUserAccountRequest'];
export type UpdateUserRequest = components['schemas']['UpdateUserAccountRequest'];

// Not 'users': that prefix is the display names' (api/users.ts), which a change here does not need to read again.
export const userKeys = {
  all: ['user-admin'] as const,
  list: (page: number, size: number) => ['user-admin', 'list', page, size] as const,
  options: ['user-admin', 'options'] as const,
  templates: (id: string) => ['user-admin', 'templates', id] as const,
};

/** The users the administrator manages, by last name, first name, then id. */
export const usersQuery = (page: number, size: number) =>
  queryOptions({
    queryKey: userKeys.list(page, size),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users', { params: { query: { Page: page, PageSize: size } }, signal })),
    placeholderData: keepPreviousData,
  });

/** Every role but Super, and the jurisdiction's agencies with those the administrator may grant (`canGrant`). */
export const userOptionsQuery = queryOptions({
  queryKey: userKeys.options,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/users/options', { signal })),
});

/** Opens the account; the answer's `temporaryPassword` is shown once and kept nowhere. */
export const createUser = (body: CreateUserRequest) => unwrap(() => api.POST('/api/v1/users', { body }));

/** Every field, as the form holds it: one left out is cleared, so the form sends back what it read, changed. */
export const updateUser = (id: string, body: UpdateUserRequest) =>
  unwrap(() => api.PUT('/api/v1/users/{id}', { params: { path: { id } }, body }));

/** A temporary password in place of the user's, shown once and kept nowhere. */
export const resetPassword = (id: string) =>
  unwrap(() => api.POST('/api/v1/users/{id}/password-reset', { params: { path: { id } } }));

export const unlockUser = (id: string) =>
  unwrap(() => api.POST('/api/v1/users/{id}/unlock', { params: { path: { id } } }));

/** Turns off the user's authenticator app (a lost or replaced phone); they set up a new one at their next sign-in. */
export const resetTwoStep = (id: string) =>
  unwrap(() => api.POST('/api/v1/users/{id}/mfa-reset', { params: { path: { id } } }));

export const deleteUser = (id: string) => unwrap(() => api.DELETE('/api/v1/users/{id}', { params: { path: { id } } }));

/**
 * How many narrative templates of their own somebody who has left still has (roadmap 3.11, D32); `count` is null while they still
 * write reports. The server never says what one is called.
 */
export const leftTemplatesQuery = (id: string) =>
  queryOptions({
    queryKey: userKeys.templates(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/{id}/narrative-templates', { params: { path: { id } }, signal })),
  });

export const deleteLeftTemplates = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/users/{id}/narrative-templates', { params: { path: { id } } }));
