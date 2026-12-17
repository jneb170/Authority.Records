// The Charges screen (classic retirement B5b), for holders of charge.seed or admin.charges, as the classic page's one
// policy asked (a Supervisor browses, an Admin changes); anyone else gets "Page not found" (layout/areas.ts) and the server
// refuses the requests itself. The classic address (/admin/charges) redirects here (ClassicRedirects).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireAnyOf } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { ChargesScreen } from './ChargesScreen';

const charges = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/charges',
  beforeLoad: ({ context }) => requireAnyOf(context.user, [Permissions.chargeSeed, Permissions.adminCharges]),
  component: ChargesScreen,
});

export const chargeRoutes = [charges] as const;
