// Roles, permissions and holders for the tests of the roles screens (roadmap 1.3R PR 6).
import type { AgencyRole, PermissionEntry, PermissionHolders, RolePreview } from './api';
import { toGrantList, type Grants } from './roleEditor';

export const entry = (permission: string, over: Partial<PermissionEntry> = {}): PermissionEntry => ({
  permission,
  area: 'Incidents',
  description: `Do ${permission}`,
  module: 'incidents',
  moduleName: 'Incidents',
  scopable: (over.scopes?.length ?? 1) > 1,
  scopes: ['agency'],
  requires: [],
  restrictedAccess: false,
  heldOnlyBy: null,
  ...over,
});

export function role(
  name: string,
  { grants = {}, defaults = {}, ...over }: Partial<Omit<AgencyRole, 'grants'>> & { grants?: Grants; defaults?: Grants } = {},
): AgencyRole {
  return {
    name,
    displayName: name,
    description: `What ${name} is for.`,
    permissions: Object.keys(grants),
    defaultPermissions: Object.keys(defaults),
    lockedPermissions: [],
    isCustomized: false,
    version: 1,
    grants: toGrantList(grants),
    basis: null,
    kind: 'Default',
    basedOn: null,
    isRetired: false,
    defaultGrants: toGrantList(defaults),
    pending: [],
    notice: null,
    heldForGood: false,
    ...over,
  };
}

type Holder = PermissionHolders['users']['items'][number];

export const person = (
  userId: string,
  displayName: string,
  fromRoles: Record<string, string>,
  over: Partial<Holder> = {},
): Holder => ({
  userId,
  displayName,
  isActive: true,
  hasHomeAgency: true,
  scope: 'agency',
  effectiveScope: 'agency',
  inEffect: true,
  notInEffect: null,
  fromRoles: Object.entries(fromRoles).map(([key, scope]) => ({ role: key, displayName: key, scope, startsOn: null, endsOn: null })),
  laterRoles: [],
  ...over,
});

export const holdersOf = (permission: string, items: Holder[], totalCount = items.length): PermissionHolders => ({
  permission,
  area: '',
  description: permission,
  module: 'incidents',
  moduleName: 'Incidents',
  moduleEnabled: true,
  limitedToUnits: false,
  scopesByUnit: false,
  roles: [],
  users: { items, totalCount, pageNumber: 1, pageSize: 200, totalPages: 1, firstItemNumber: 1, lastItemNumber: items.length },
});

export const preview = (over: Partial<RolePreview> = {}): RolePreview => ({
  role: null,
  displayName: null,
  isRetired: false,
  organizationScope: 'AgencyWide',
  modules: [],
  restricted: [],
  requirementsMissing: [],
  separation: [],
  cannotGrant: [],
  ...over,
});
