// The review queue's route (roadmap 1G.0 PR 8), for holders of interface.review. It belongs to the interfaces module; where
// the agency has switched it off the page says so. One route: the open suggestion is in the search, so the list stays.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { queueSearch } from './listSearch';
import { QueueScreen } from './QueueScreen';

const queue = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incoming',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.interfaceReview, 'interfaces'),
  validateSearch: queueSearch,
  component: function IncomingRoute() {
    return <QueueScreen search={queue.useSearch()} />;
  },
});

export const incomingRoutes = [queue] as const;
