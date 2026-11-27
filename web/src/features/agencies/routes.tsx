// The agency setup wizard's route. Only a jurisdiction admin holds jurisdiction.agency-setup: anyone else gets
// "Page not found", as for an area they cannot read (layout/areas.ts). The server still refuses the requests itself.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { AgencySetupScreen } from './AgencySetupScreen';

const setup = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/agencies/setup',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.agencySetUp),
  component: AgencySetupScreen,
});

export const agencyRoutes = [setup] as const;
