// The administration screens of 1.3R: the agency's structure (units, shifts) on admin.org, and its modules, its roles (PR 6) and the
// settings of its roles (3.11 PR 11) on admin.roles (R23). Whoever reviews access (audit.read; PR 7, question 11) reads the personnel,
// a person and the roles, and changes nothing there; whoever manages users (admin.users) reaches a person from the Users screen. Not
// admin.roles alone: who holds a role is on the role's screen. Anyone else gets "Page not found" (layout/areas.ts); the server refuses
// the requests itself. Each route takes a list of permissions, any one enough (`requireAnyOf`), and the screen shows each part to its
// own. The selected unit and the personnel list's filters are search parameters, so they can be bookmarked and restored with Back.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireAnyOf } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { ModulesScreen } from './ModulesScreen';
import { PersonnelScreen } from './PersonnelScreen';
import { personnelSearch } from './personnelSearch';
import { PersonScreen } from './PersonScreen';
import { RoleNewScreen } from './RoleNewScreen';
import { RoleScreen } from './RoleScreen';
import { RoleSettingsScreen } from './RoleSettingsScreen';
import { RolesScreen } from './RolesScreen';
import { ShiftsScreen } from './ShiftsScreen';
import { UnitsScreen } from './UnitsScreen';

type Guard = { context: { user: Parameters<typeof requireAnyOf>[0] } };
const structure = ({ context }: Guard) => requireAnyOf(context.user, [Permissions.adminOrg]);
const personnelGuard = ({ context }: Guard) =>
  requireAnyOf(context.user, [Permissions.adminOrg, Permissions.auditRead]);
const personGuard = ({ context }: Guard) =>
  requireAnyOf(context.user, [Permissions.adminOrg, Permissions.adminUsers, Permissions.auditRead]);
const rolesGuard = ({ context }: Guard) => requireAnyOf(context.user, [Permissions.adminRoles]);
const rolesReadGuard = ({ context }: Guard) =>
  requireAnyOf(context.user, [Permissions.adminRoles, Permissions.auditRead]);

// A unit is addressed by its id; anything else is dropped rather than refused, and the screen shows no unit.
export const unitsSearch = z.object({ unit: z.guid().optional().catch(undefined) });

const units = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/units',
  beforeLoad: structure,
  validateSearch: unitsSearch,
  component: function UnitsRoute() {
    const { unit } = units.useSearch();
    return <UnitsScreen selected={unit} />;
  },
});

const shifts = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/shifts',
  beforeLoad: structure,
  component: ShiftsScreen,
});

const personnel = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/personnel',
  beforeLoad: personnelGuard,
  validateSearch: personnelSearch,
  component: function PersonnelRoute() {
    const { inactive, unsaid } = personnel.useSearch();
    return <PersonnelScreen includeInactive={inactive === true} onlyUnsaid={unsaid === true} />;
  },
});

const person = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/personnel/$userId',
  beforeLoad: personGuard,
  component: function PersonRoute() {
    const { userId } = person.useParams();
    return <PersonScreen key={userId} userId={userId} />;
  },
});

const modules = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/modules',
  beforeLoad: rolesGuard,
  component: ModulesScreen,
});

const roles = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/roles',
  beforeLoad: rolesReadGuard,
  component: RolesScreen,
});

const roleNew = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/roles/new',
  beforeLoad: rolesGuard,
  component: RoleNewScreen,
});

// Addressed by the role's key, which never changes: a default role's code name, or custom- and twelve letters and digits. No key
// is "new" or "settings", the two addresses beside it.
const role = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/roles/$role',
  beforeLoad: rolesReadGuard,
  component: function RoleRoute() {
    const { role: key } = role.useParams();
    return <RoleScreen key={key} roleKey={key} />;
  },
});

const roleSettings = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/roles/settings',
  beforeLoad: rolesGuard,
  component: RoleSettingsScreen,
});

export const adminRoutes = [units, shifts, personnel, person, modules, roles, roleNew, role, roleSettings] as const;
