// The offline trial's route (roadmap 3.10, PR 4). Beside `signedInRoute`, not under it: that one asks the server who is signed in
// before anything is shown, and this page has to open with no connection.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { rootRoute } from '../../routes/base';
import { OfflineTrialScreen } from './OfflineTrialScreen';

export const offlineTrialRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/offline-trial',
  validateSearch: z.object({
    from: z.string().optional().catch(undefined),
    idle: z.string().optional().catch(undefined),
  }),
  component: function OfflineTrialRoute() {
    const { from, idle } = offlineTrialRoute.useSearch();
    const navigate = offlineTrialRoute.useNavigate();
    return (
      <OfflineTrialScreen
        from={from}
        idle={idle}
        // Taken once: a reload of the page is no second comparison.
        onIdleRead={() => void navigate({ search: { from }, replace: true })}
      />
    );
  },
});
