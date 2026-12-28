// The routes of Super's screens: the Installation notice, the Former administrators' templates and, on the public demo, its
// visits. Only the Super role holds super.jurisdictions and super.audit-read: anyone else, a jurisdiction administrator
// included, gets "Page not found" (layout/areas.ts). The server still refuses the requests itself.
import { createRoute, notFound } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { signInOptionsQuery } from '../../auth/session';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { demoVisitsParams, demoVisitsSearch } from './demoVisitsApi';
import { DemoVisitsScreen } from './DemoVisitsScreen';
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

const demoVisits = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/demo-visits',
  // Only the demo has visits: on an agency's own installation the page is not there for Super either.
  beforeLoad: async ({ context }) => {
    requireRead(context.user, Permissions.superAuditRead);
    if (!(await context.queryClient.ensureQueryData(signInOptionsQuery)).demoSignIn) throw notFound();
  },
  validateSearch: demoVisitsSearch,
  component: function DemoVisitsRoute() {
    return <DemoVisitsScreen params={demoVisitsParams(demoVisits.useSearch())} />;
  },
});

export const installationRoutes = [notice, formerAdministrators, demoVisits] as const;
