// The agency's structure for its administrator (roadmap 1.3R, PR 2; Modules.Records.UI/Api/OrganizationApiEndpoints.cs):
// units, shifts, who is assigned where, a unit's default restriction (RestrictionApiEndpoints.cs), the reads the
// unit-scope readiness panel needs (R25), and the agency's modules (ModuleApiEndpoints.cs). The structure needs
// admin.org, a unit's default restriction record.restrict, the roles and the modules admin.roles; reading the units,
// shifts and settings needs config.read. Who holds which role in the agency (PR 7; RoleAssignmentApiEndpoints.cs) is read by
// whoever manages users, admin.users, and by whoever reviews access, audit.read, from reads of their own (AccessReviewApiEndpoints.cs). The server refuses every request on its own. Each change takes its body as one
// object, so a field added to a body (1.3R PR 4's confirmRestrictedAccess) changes no call site. Dates are agency-local
// calendar dates (`yyyy-MM-dd`).
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import { mySettingsQuery } from '../../api/mySettings';
import { sessionQuery } from '../../auth/session';
import type { components } from '../../api/schema.gen';

export type OrgUnit = components['schemas']['OrgUnitDto'];
export type Shift = components['schemas']['ShiftDto'];
export type UnitMember = components['schemas']['UnitMemberDto'];
export type UnitAssignment = components['schemas']['UnitAssignmentDto'];
export type Personnel = components['schemas']['PersonnelDto'];
export type AgencySettingsView = components['schemas']['AgencySettingsView'];
export type AgencyRoles = components['schemas']['AgencyRolesResponse'];
export type CreateUnitRequest = components['schemas']['CreateOrgUnitRequest'];
export type UpdateUnitRequest = components['schemas']['UpdateOrgUnitRequest'];
export type CreateShiftRequest = components['schemas']['ShiftRequest'];
export type UpdateShiftRequest = components['schemas']['UpdateShiftRequest'];
export type SetDefaultRestrictionRequest = components['schemas']['SetUnitDefaultRestrictionRequest'];
export type AssignUserRequest = components['schemas']['AssignUserRequest'];
export type EndAssignmentRequest = components['schemas']['EndAssignmentRequest'];
/** What a form makes of a request: whether restricted access was confirmed is added as it is sent (`useConfirmedChange`). */
export type Unconfirmed<T extends { confirmRestrictedAccess: boolean }> = Omit<T, 'confirmRestrictedAccess'>;
export type AgencyModule = components['schemas']['AgencyModuleDto'];
export type SetModuleRequest = components['schemas']['SetAgencyModuleRequest'];
export type SetModuleUnitsRequest = components['schemas']['SetModuleUnitsRequest'];

export type PersonRoles = components['schemas']['UserRoleAssignmentsDto'];
export type RoleAssignment = components['schemas']['RoleAssignmentDto'];
export type StandingRole = components['schemas']['StandingRoleDto'];
export type HeldRole = components['schemas']['HeldRoleDto'];
export type Affiliation = components['schemas']['UserAffiliation'];
export type EffectiveAccess = components['schemas']['EffectiveAccessDto'];
export type EffectivePermission = components['schemas']['EffectivePermissionDto'];
export type ReviewPerson = components['schemas']['ReviewPersonDto'];
export type ReviewRole = components['schemas']['ReviewRoleDto'];
export type RoleHolders = components['schemas']['RoleHoldersDto'];
export type RoleHolder = components['schemas']['RoleHolderDto'];
export type AssignRoleRequest = components['schemas']['AssignRoleRequest'];
export type RoleToGive = components['schemas']['UserRoleOptionDto'];

/** Which of two reads of the same thing: the one of whoever manages it, or the access review's (audit.read), which says the same. */
export type Reader = 'manager' | 'reviewer';

export const adminKeys = {
  all: ['admin'] as const,
  units: ['admin', 'units'] as const,
  members: (unitId: string, on: string, beneath: boolean) =>
    ['admin', 'units', unitId, 'members', on, beneath] as const,
  shifts: ['admin', 'shifts'] as const,
  personnel: ['admin', 'personnel'] as const,
  // Under personnel: a change of assignments refreshes the list's primary units with the same invalidation.
  assignments: (userId: string) => ['admin', 'personnel', userId, 'assignments'] as const,
  person: (userId: string) => ['admin', 'personnel', userId, 'person'] as const,
  personRoles: (userId: string, reader: Reader) => ['admin', 'personnel', userId, 'roles', reader] as const,
  reviewPeople: ['admin', 'personnel', 'review'] as const,
  // Not under personnel: each read is a line of the audit trail, so only what changes somebody's access asks for it again.
  personAccess: (userId: string) => ['admin', 'person-access', userId] as const,
  modules: ['admin', 'modules'] as const,
  settings: ['admin', 'settings'] as const,
  roles: ['admin', 'roles'] as const,
  // Under roles: a change to a role refreshes them all.
  allRoles: ['admin', 'roles', 'all'] as const,
  roleSettings: ['admin', 'roles', 'settings'] as const,
  reviewRoles: ['admin', 'roles', 'review'] as const,
  rolesToGive: ['admin', 'roles', 'to-give'] as const,
  // Not under roles, as below: what a role grants is not who holds it.
  holders: ['admin', 'role-holders'] as const,
  roleHolders: (role: string) => ['admin', 'role-holders', role] as const,
  permissions: ['admin', 'permissions'] as const,
  // Not under roles: each read is a line of the audit trail, so a save does not ask again for what it is about to replace.
  rolePreview: (role: string | null, version: number, grants: string) =>
    ['admin', 'role-preview', role, version, grants] as const,
  permissionHolders: (permission: string) => ['admin', 'permission-holders', permission] as const,
};

/** Every unit, inactive ones included: the administrator sees the whole structure, inactive units marked. */
export const unitsQuery = queryOptions({
  queryKey: adminKeys.units,
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/units', { params: { query: { includeInactive: true } }, signal })),
});

/** Who is assigned to the unit on an agency-local date, with the units beneath it when asked. */
export const unitMembersQuery = (unitId: string, on: string, includeUnitsBeneath: boolean) =>
  queryOptions({
    queryKey: adminKeys.members(unitId, on, includeUnitsBeneath),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/units/{id}/members', {
          params: { path: { id: unitId }, query: { on, includeUnitsBeneath } },
          signal,
        }),
      ),
  });

/** Every shift, inactive ones included. */
export const shiftsQuery = queryOptions({
  queryKey: adminKeys.shifts,
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/shifts', { params: { query: { includeInactive: true } }, signal })),
});

/** The agency's users with their primary unit today, unassigned ones included (admin.org). */
export const personnelQuery = queryOptions({
  queryKey: adminKeys.personnel,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/personnel', { signal })),
});

/**
 * One person's row of that list (admin.org; ruling of 13 December, Q3), so that opening somebody's screen reads nobody else. A demo
 * visitor's account is in neither, though their roles can be read.
 */
export const personQuery = (userId: string) =>
  queryOptions({
    queryKey: adminKeys.person(userId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/personnel/{userId}', { params: { path: { userId } }, signal })),
  });

/**
 * A person's roles in the agency, the standing ones and those given for dates, with who the person is and whether they are agency
 * personnel: for whoever manages them (admin.users), or whoever reviews access (audit.read), who may read more people than they manage.
 */
export const personRolesQuery = (userId: string, reader: Reader) =>
  queryOptions({
    queryKey: adminKeys.personRoles(userId, reader),
    queryFn: ({ signal }) => {
      const options = { params: { path: { userId } }, signal };
      return unwrap(() =>
        reader === 'manager'
          ? api.GET('/api/v1/personnel/{userId}/roles', options)
          : api.GET('/api/v1/access-review/people/{userId}/roles', options),
      );
    },
  });

/**
 * What a person may do in the agency today, permission by permission: admin.roles, or audit.read's own read. Asked only once its
 * section is opened, and again after a change of the person made here or once the page was left (a role or a module changed on
 * another screen changes it too): the audit log has a row for each.
 */
export const personAccessQuery = (userId: string, reader: Reader) =>
  queryOptions({
    queryKey: [...adminKeys.personAccess(userId), reader] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        reader === 'manager'
          ? api.GET('/api/v1/users/{id}/access', { params: { path: { id: userId } }, signal })
          : api.GET('/api/v1/access-review/people/{userId}/access', { params: { path: { userId } }, signal }),
      ),
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
  });

/** The most people one page of the access review's list gives (ListPaging.MaxPageSize). */
const reviewPage = 200;

/** Everybody in the agency with the roles they hold and whether they are agency personnel, every page of it (audit.read). */
export const reviewPeopleQuery = queryOptions({
  queryKey: adminKeys.reviewPeople,
  queryFn: async ({ signal }) => {
    // By id: somebody added between two pages would move another person onto both.
    const people = new Map<string, ReviewPerson>();
    for (let page = 1; ; page++) {
      const read = await unwrap(() =>
        api.GET('/api/v1/access-review/people', { params: { query: { Page: page, PageSize: reviewPage } }, signal }),
      );
      for (const person of read.items) people.set(person.userId, person);
      // A page past the last one answers with the last.
      if (read.pageNumber * read.pageSize >= read.totalCount || read.pageNumber < page) return [...people.values()];
    }
  },
  refetchOnWindowFocus: false,
});

/** Every assignment of a user in the agency, cancelled ones included (admin.org). */
export const userAssignmentsQuery = (userId: string) =>
  queryOptions({
    queryKey: adminKeys.assignments(userId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/personnel/{userId}/assignments', { params: { path: { userId } }, signal })),
  });

/** Every module, with whether the agency uses it and the units it is limited to (admin.roles). */
export const modulesQuery = queryOptions({
  queryKey: adminKeys.modules,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/modules', { signal })),
});

/** Every setting the agency can change, with its value (config.read): the readiness panel reads OrganizationScope. */
export const agencySettingsViewQuery = queryOptions({
  queryKey: adminKeys.settings,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/configuration/settings', { signal })),
});

/** The agency's roles with their grants and scopes (admin.roles). */
export const rolesQuery = queryOptions({
  queryKey: adminKeys.roles,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/roles', { signal })),
});

export const createUnit = (body: CreateUnitRequest) => unwrap(() => api.POST('/api/v1/units', { body }));

/** Every field, and the version the list returned; a parentId other than the unit's own moves it. */
export const updateUnit = (id: string, body: UpdateUnitRequest) =>
  unwrap(() => api.PUT('/api/v1/units/{id}', { params: { path: { id } }, body }));

export const deactivateUnit = (id: string) =>
  unwrap(() => api.POST('/api/v1/units/{id}/deactivate', { params: { path: { id } } }));

export const reactivateUnit = (id: string) =>
  unwrap(() => api.POST('/api/v1/units/{id}/reactivate', { params: { path: { id } } }));

/** Sensitive or Internal, or null to clear; a reason either way (record.restrict, and the category's permission). */
export const setUnitDefaultRestriction = (unitId: string, body: SetDefaultRestrictionRequest) =>
  unwrap(() => api.PUT('/api/v1/units/{unitId}/default-restriction', { params: { path: { unitId } }, body }));

export const createShift = (body: CreateShiftRequest) => unwrap(() => api.POST('/api/v1/shifts', { body }));

export const updateShift = (id: string, body: UpdateShiftRequest) =>
  unwrap(() => api.PUT('/api/v1/shifts/{id}', { params: { path: { id } }, body }));

export const deactivateShift = (id: string) =>
  unwrap(() => api.POST('/api/v1/shifts/{id}/deactivate', { params: { path: { id } } }));

export const reactivateShift = (id: string) =>
  unwrap(() => api.POST('/api/v1/shifts/{id}/reactivate', { params: { path: { id } } }));

/** Assigns a user to a unit from a date (nobody changes their own assignments); answers the assignment's id. */
export const assignUser = (userId: string, body: AssignUserRequest) =>
  unwrap(() => api.POST('/api/v1/personnel/{userId}/assignments', { params: { path: { userId } }, body }));

/**
 * Sets or clears a person's badge or ID number in the agency (post-MVP item 1): it is copied onto a report that names them
 * as an officer. Nobody sets their own, and a number another person of the agency has is refused.
 */
export const setBadgeNumber = (userId: string, badgeNumber: string | null) =>
  unwrap(() => api.PUT('/api/v1/personnel/{userId}/badge', { params: { path: { userId } }, body: { badgeNumber } }));

/**
 * Ends an assignment on a date, its last day (a past date too, while the assignment has not ended before today), from the
 * version the person's assignments were read at.
 */
export const endAssignment = (id: string, body: EndAssignmentRequest) =>
  unwrap(() => api.POST('/api/v1/assignments/{id}/end', { params: { path: { id } }, body }));

/**
 * Cancels an assignment that starts today or later, from the version the person's assignments were read at; it stays in the
 * history as cancelled.
 */
export const cancelAssignment = (id: string, expectedVersion: number) =>
  unwrap(() => api.DELETE('/api/v1/assignments/{id}', { params: { path: { id }, query: { expectedVersion } } }));

/**
 * The agency's roles that can be given for dates, its own included and none it has retired (admin.users): `agencyRoles` of the Users
 * screen's options, asked for here because one feature does not reach into another. `roles` there are the ones held for good.
 */
export const rolesToGiveQuery = queryOptions({
  queryKey: adminKeys.rolesToGive,
  queryFn: async ({ signal }): Promise<RoleToGive[]> =>
    (await unwrap(() => api.GET('/api/v1/users/options', { signal }))).agencyRoles,
});

/** Gives somebody a role in this agency from a day, today or later, until its last day, or with none (`endsOn` null). */
export const assignRole = (userId: string, body: AssignRoleRequest) =>
  unwrap(() => api.POST('/api/v1/personnel/{userId}/roles', { params: { path: { userId } }, body }));

/** A nearer last day for a role given to somebody, from the version the person's roles were read at. */
export const endRoleAssignment = (id: string, endsOn: string, expectedVersion: number) =>
  unwrap(() =>
    api.POST('/api/v1/role-assignments/{id}/end', { params: { path: { id } }, body: { endsOn, expectedVersion } }),
  );

/** Stops a role somebody has now, at once. */
export const revokeRoleAssignment = (id: string, expectedVersion: number) =>
  unwrap(() =>
    api.POST('/api/v1/role-assignments/{id}/revoke', { params: { path: { id } }, body: { expectedVersion } }),
  );

/** Calls off a role before it starts, or on its first day; it stays in the history as cancelled. */
export const cancelRoleAssignment = (id: string, expectedVersion: number) =>
  unwrap(() => api.DELETE('/api/v1/role-assignments/{id}', { params: { path: { id }, query: { expectedVersion } } }));

/** Says whether somebody is agency personnel, or, with null, takes back what was said (R27). */
export const setAffiliation = (userId: string, affiliation: Affiliation) =>
  unwrap(() =>
    api.PUT('/api/v1/personnel/{userId}/affiliation', { params: { path: { userId } }, body: { affiliation } }),
  );

/**
 * After a change to somebody's roles or units: their page and the personnel list, who holds each role, and, where its section is
 * open, what they may do today.
 */
export const refreshPerson = (client: QueryClient, userId: string) =>
  Promise.all([
    client.invalidateQueries({ queryKey: adminKeys.personnel }),
    client.invalidateQueries({ queryKey: adminKeys.personAccess(userId) }),
    client.invalidateQueries({ queryKey: adminKeys.holders }),
  ]);

/** Switches a module on or off for the agency, from the version the list returned; answers the new version. */
export const setModule = (key: string, body: SetModuleRequest) =>
  unwrap(() => api.PUT('/api/v1/modules/{key}', { params: { path: { key } }, body }));

/**
 * Limits a module to members of some units (and of the units beneath them), or lifts the limit; limited with no unit
 * hides it from everyone. From the version the list returned; answers the new version.
 */
export const setModuleUnits = (key: string, body: SetModuleUnitsRequest) =>
  unwrap(() => api.PUT('/api/v1/modules/{key}/units', { params: { path: { key } }, body }));

export type AgencyRole = components['schemas']['AgencyRoleDto'];
export type RoleGrant = components['schemas']['RoleGrantDto'];
export type PermissionEntry = components['schemas']['PermissionCatalogEntryDto'];
export type PermissionHolders = components['schemas']['PermissionHoldersDto'];
export type RolePreview = components['schemas']['RoleGrantPreviewDto'];

/** Every role of the agency, retired ones included, for the roles screens (roadmap 1.3R PR 6; admin.roles). */
export const allRolesQuery = queryOptions({
  queryKey: adminKeys.allRoles,
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/roles', { params: { query: { includeRetired: true } }, signal })),
});

/** The same roles for whoever reviews access (audit.read), each permission in words, since that reader can't read the catalogue. */
export const reviewRolesQuery = queryOptions({
  queryKey: adminKeys.reviewRoles,
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/access-review/roles', { params: { query: { includeRetired: true } }, signal })),
});

/** Who holds a role on a day: today in the agency when `on` is null, or a later one. Each read is a row of the audit log. */
export const roleHoldersQuery = (role: string, on: string | null, reader: Reader) =>
  queryOptions({
    queryKey: [...adminKeys.roleHolders(role), on, reader] as const,
    queryFn: ({ signal }) => {
      const options = { params: { path: { role }, query: on === null ? {} : { on } }, signal };
      return unwrap(() =>
        reader === 'manager'
          ? api.GET('/api/v1/roles/{role}/holders', options)
          : api.GET('/api/v1/access-review/roles/{role}/holders', options),
      );
    },
    refetchOnWindowFocus: false,
  });

/** Every permission an agency's roles may hold, with its module, words, scopes and needs: the code's, the same everywhere. */
export const permissionCatalogQuery = queryOptions({
  queryKey: adminKeys.permissions,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/permissions', { signal })),
  staleTime: Infinity,
});

/** The most users one page of a permission's holders gives (ListPaging.MaxPageSize). */
const holdersPage = 200;

/**
 * Who holds a permission in the agency, and through which roles. Read only when the answer is shown: its audit row names them.
 * Nothing of it is kept: the change just made may have taken it from somebody, so each question reads it anew, and once.
 */
export const permissionHoldersQuery = (permission: string) =>
  queryOptions({
    queryKey: adminKeys.permissionHolders(permission),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/permissions/{permission}/holders', {
          params: { path: { permission }, query: { Page: 1, PageSize: holdersPage } },
          signal,
        }),
      ),
    gcTime: 0,
    refetchOnWindowFocus: false,
  });

/**
 * What somebody with the role can see and do, in the server's words (R7): of a role as saved (`grants` null), of a set not yet
 * saved for it, or of a set for no role yet (`role` null). `version` is the role's, so a save asks again.
 */
export const rolePreviewQuery = (role: string | null, version: number, grants: RoleGrant[] | null) =>
  queryOptions({
    queryKey: adminKeys.rolePreview(role, version, JSON.stringify(grants)),
    queryFn: ({ signal }) => unwrap(() => api.POST('/api/v1/roles/preview', { body: { role, grants }, signal })),
  });

export const createRole = (body: components['schemas']['CreateAgencyRoleRequest']) =>
  unwrap(() => api.POST('/api/v1/roles', { body }));

/** On a default role a null name or description puts back the standard one. */
export const updateRole = (role: string, body: components['schemas']['UpdateAgencyRoleRequest']) =>
  unwrap(() => api.PUT('/api/v1/roles/{role}', { params: { path: { role } }, body }));

export const setRoleGrants = (role: string, body: components['schemas']['SetAgencyRoleGrantsRequest']) =>
  unwrap(() => api.PUT('/api/v1/roles/{role}/grants', { params: { path: { role } }, body }));

export const resetRole = (role: string, body: components['schemas']['ResetAgencyRoleRequest']) =>
  unwrap(() => api.POST('/api/v1/roles/{role}/reset', { params: { path: { role } }, body }));

export const acceptRoleDefaults = (role: string, body: components['schemas']['AcceptDefaultPermissionsRequest']) =>
  unwrap(() => api.POST('/api/v1/roles/{role}/accept-defaults', { params: { path: { role } }, body }));

export const retireRole = (role: string, body: components['schemas']['RetireAgencyRoleRequest']) =>
  unwrap(() => api.POST('/api/v1/roles/{role}/retire', { params: { path: { role } }, body }));

export const reinstateRole = (role: string, body: components['schemas']['ReinstateAgencyRoleRequest']) =>
  unwrap(() => api.POST('/api/v1/roles/{role}/reinstate', { params: { path: { role } }, body }));

/**
 * After a change to a role: everything read about the roles, and what the administrator has themselves, since the role may be one
 * of theirs: their permissions (/auth/me, which the menu follows) and their starting screen.
 */
export const refreshRoles = (client: QueryClient) =>
  Promise.all([
    client.invalidateQueries({ queryKey: adminKeys.roles }),
    client.invalidateQueries({ queryKey: sessionQuery.queryKey }),
    client.invalidateQueries({ queryKey: mySettingsQuery.queryKey }),
  ]);

export type RoleSettings = components['schemas']['RoleSettingsDto'];
export type SettingByRole = components['schemas']['SettingByRoleDto'];
export type RoleSetting = components['schemas']['RoleSettingDto'];
export type RoleRank = components['schemas']['RoleRankDto'];

/** The roles' order and what the agency gave each role (roadmap 3.11 PR 11; RoleApiEndpoints.cs), under admin.roles. */
export const roleSettingsQuery = queryOptions({
  queryKey: adminKeys.roleSettings,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/roles/settings', { signal })),
});

/** A value and its lock: for one role, or for everyone in the agency where `role` is null (admin.config). The lock is always said. */
export const setValueByRole = (role: string | null, key: string, value: string, locked: boolean): Promise<unknown> =>
  role === null
    ? unwrap(() =>
        api.PUT('/api/v1/configuration/settings/{key}', {
          params: { path: { key } },
          // Only where records reach by unit asks for it, and no role has a value for that.
          body: { value, locked, confirmRestrictedAccess: false },
        }),
      )
    : unwrap(() =>
        api.PUT('/api/v1/roles/{role}/settings/{key}', { params: { path: { role, key } }, body: { value, locked } }),
      );

/** Takes a role's value away, or the agency's for everyone, and the lock with it. */
export const resetValueByRole = (role: string | null, key: string): Promise<unknown> =>
  role === null
    ? unwrap(() => api.DELETE('/api/v1/configuration/settings/{key}', { params: { path: { key } } }))
    : unwrap(() => api.DELETE('/api/v1/roles/{role}/settings/{key}', { params: { path: { role, key } } }));

export const setRoleOrder = (roles: string[]) => unwrap(() => api.PUT('/api/v1/roles/order', { body: { roles } }));

export const resetRoleOrder = () => unwrap(() => api.DELETE('/api/v1/roles/order'));

/** After a change: this page, and what the administrator has themselves, whose role may be the one changed. */
export const refreshRoleSettings = (client: QueryClient) =>
  Promise.all([
    client.invalidateQueries({ queryKey: adminKeys.roleSettings }),
    client.invalidateQueries({ queryKey: mySettingsQuery.queryKey }),
  ]);
