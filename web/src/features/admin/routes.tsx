// The administration screens of 1.3R: the agency's structure (units and shifts) on admin.org (R23). Anyone else gets
// "Page not found" (layout/areas.ts); the server refuses the requests itself. Each route takes a list of permissions, any
// one enough (`requireAnyOf`), so a later screen opened by several (the person screen of PR 7) needs no second guard.
// The selected unit is a search parameter, so a unit's panel can be bookmarked and restored with Back. PR 2b adds
// personnel and modules here, PR 6 the roles.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireAnyOf } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { ShiftsScreen } from './ShiftsScreen';
import { UnitsScreen } from './UnitsScreen';

type Guard = { context: { user: Parameters<typeof requireAnyOf>[0] } };
const structure = ({ context }: Guard) => requireAnyOf(context.user, [Permissions.adminOrg]);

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

export const adminRoutes = [units, shifts] as const;
