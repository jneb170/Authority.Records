// The Users screen (classic B1b), for holders of admin.users; anyone else gets "Page not found" (layout/areas.ts) and the
// server refuses the requests itself. The page and its size are search parameters, so the list can be bookmarked.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireAnyOf } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { UsersScreen } from './UsersScreen';
import { usersSearch, withDefaults } from './usersSearch';

type Guard = { context: { user: Parameters<typeof requireAnyOf>[0] } };

const users = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/users',
  beforeLoad: ({ context }: Guard) => requireAnyOf(context.user, [Permissions.adminUsers]),
  validateSearch: usersSearch,
  component: function UsersRoute() {
    return <UsersScreen params={withDefaults(users.useSearch())} />;
  },
});

export const userRoutes = [users] as const;
