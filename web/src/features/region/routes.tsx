// The region settings screen's route. Only a jurisdiction admin holds jurisdiction.settings: anyone else, an agency's own
// administrator included, gets "Page not found" (layout/areas.ts). The server still refuses the requests itself.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { RegionSettingsScreen } from './RegionSettingsScreen';

const settings = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/region/settings',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.jurisdictionSettings),
  component: RegionSettingsScreen,
});

export const regionRoutes = [settings] as const;
