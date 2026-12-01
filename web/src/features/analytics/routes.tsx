// The analytics page's route (roadmap 1.21, D20): reports.run, as the server asks; without it, "Page not found", and
// where the agency has switched Reports off, the page says so (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { analyticsSearch } from './analyticsSearch';
import { AnalyticsScreen } from './AnalyticsScreen';

const analytics = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/analytics',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.reportsRun, 'reports'),
  validateSearch: analyticsSearch,
  component: function AnalyticsRoute() {
    return <AnalyticsScreen search={analytics.useSearch()} />;
  },
});

export const analyticsRoutes = [analytics] as const;
