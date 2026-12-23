// The region's screens: its settings, and the picklists it publishes. Only a jurisdiction admin holds jurisdiction.settings: anyone else, an agency's own
// administrator included, gets "Page not found" (layout/areas.ts). The server still refuses the requests itself.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { RegionPicklistScreen } from './RegionPicklistScreen';
import { RegionPicklistsScreen } from './RegionPicklistsScreen';
import { RegionSettingsScreen } from './RegionSettingsScreen';

const settings = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/region/settings',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.jurisdictionSettings),
  component: RegionSettingsScreen,
});

const picklists = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/region/picklists',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.jurisdictionSettings),
  component: RegionPicklistsScreen,
});

const picklist = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/region/picklists/$type',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.jurisdictionSettings),
  component: function RegionPicklistRoute() {
    const { type } = picklist.useParams();
    return <RegionPicklistScreen key={type} type={type} />;
  },
});

export const regionRoutes = [settings, picklists, picklist] as const;
