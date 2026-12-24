// The routes of Super's screens: the Installation notice and the Former administrators' templates. Only the Super role holds
// super.jurisdictions: anyone else, a jurisdiction administrator included, gets "Page not found" (layout/areas.ts). The server
// still refuses the requests itself.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { FormerAdministratorsScreen } from './FormerAdministratorsScreen';
import { InstallationNoticeScreen } from './InstallationNoticeScreen';

const notice = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/installation-notice',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.superJurisdictions),
  component: InstallationNoticeScreen,
});

const formerAdministrators = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/former-administrators',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.superJurisdictions),
  component: FormerAdministratorsScreen,
});

export const installationRoutes = [notice, formerAdministrators] as const;
