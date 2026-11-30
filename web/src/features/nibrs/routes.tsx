// The NIBRS work queue's route (roadmap 1.2 PR 9). Its tab, page and page size are search parameters, so the queue can
// be bookmarked and restored with Back. A user without nibrs.report gets "Page not found" (requireRead,
// layout/areas.ts). NIBRS belongs to the core "On every record" module (ModuleCatalog.Records, area "nibrs"), which an
// agency cannot switch off; its key is given all the same, so the page would say the module is switched off if it ever
// were, and /auth/me leaves nibrs.report out of the session whenever its module is off.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { NibrsQueueScreen } from './NibrsQueueScreen';
import { nibrsQueueSearch, withDefaults } from './listSearch';

/** ModuleCatalog.Records: the module that owns the nibrs permissions. */
const module = 'records';

const queue = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/nibrs/queue',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.nibrsReport, module),
  validateSearch: nibrsQueueSearch,
  component: function NibrsQueueRoute() {
    return <NibrsQueueScreen view={withDefaults(queue.useSearch())} />;
  },
});

export const nibrsRoutes = [queue] as const;
