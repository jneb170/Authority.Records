// The administration screens of 1.3R: the agency's structure (units, shifts, personnel and a person's unit assignments)
// on admin.org, and its modules and the settings of its roles (3.11 PR 11) on admin.roles (R23). Anyone else gets "Page not found" (layout/areas.ts); the server
// refuses the requests itself. Each route takes a list of permissions, any one enough (`requireAnyOf`), so the person
// screen, which PR 7 opens to admin.users and audit.read as well, needs no second guard. The selected unit and the
// personnel list's inactive accounts are search parameters, so either can be bookmarked and restored with Back. PR 6
// adds the roles here.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireAnyOf } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { ModulesScreen } from './ModulesScreen';
import { PersonnelScreen } from './PersonnelScreen';
import { PersonScreen } from './PersonScreen';
import { RoleSettingsScreen } from './RoleSettingsScreen';
import { ShiftsScreen } from './ShiftsScreen';
import { UnitsScreen } from './UnitsScreen';

type Guard = { context: { user: Parameters<typeof requireAnyOf>[0] } };
const structure = ({ context }: Guard) => requireAnyOf(context.user, [Permissions.adminOrg]);
const rolesGuard = ({ context }: Guard) => requireAnyOf(context.user, [Permissions.adminRoles]);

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

// Inactive accounts are listed only when asked; anything but true is dropped.
export const personnelSearch = z.object({ inactive: z.boolean().optional().catch(undefined) });

const personnel = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/personnel',
  beforeLoad: structure,
  validateSearch: personnelSearch,
  component: function PersonnelRoute() {
    const { inactive } = personnel.useSearch();
    return <PersonnelScreen includeInactive={inactive === true} />;
  },
});

const person = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/personnel/$userId',
  beforeLoad: structure,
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

// Beside the Roles screens to come (1.3R PR 6), whose own addresses are /admin/roles and /admin/roles/{key}: no role has this key.
const roleSettings = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/roles/settings',
  beforeLoad: rolesGuard,
  component: RoleSettingsScreen,
});

export const adminRoutes = [units, shifts, personnel, person, modules, roleSettings] as const;
