// The region's screens: its settings, the picklists it publishes, and its narrative templates. Only a jurisdiction admin holds jurisdiction.settings: anyone else, an agency's own
// administrator included, gets "Page not found" (layout/areas.ts). The server still refuses the requests itself.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { RegionNarrativeTemplatesScreen } from './RegionNarrativeTemplatesScreen';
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

const narrativeTemplates = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/region/narrative-templates',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.jurisdictionSettings),
  component: RegionNarrativeTemplatesScreen,
});

export const regionRoutes = [settings, picklists, picklist, narrativeTemplates] as const;
