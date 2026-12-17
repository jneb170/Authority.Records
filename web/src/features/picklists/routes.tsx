// The Picklists screens (classic retirement B5), for holders of admin.picklists, as the classic pages asked; anyone else
// gets "Page not found" (layout/areas.ts) and the server refuses the requests itself. The classic addresses
// (/admin/picklists and /admin/picklists/{type}) redirect here (ClassicRedirects). The type is a path parameter: the
// server's type key, such as EyeColor (no dot, as every client path).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireAnyOf } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { PicklistItemsScreen } from './PicklistItemsScreen';
import { PicklistListsScreen } from './PicklistListsScreen';

type Guard = { context: { user: Parameters<typeof requireAnyOf>[0] } };
const guard = ({ context }: Guard) => requireAnyOf(context.user, [Permissions.adminPicklists]);

const lists = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/picklists',
  beforeLoad: guard,
  component: PicklistListsScreen,
});

const items = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/picklists/$type',
  beforeLoad: guard,
  component: function PicklistItemsRoute() {
    const { type } = items.useParams();
    return <PicklistItemsScreen type={type} />;
  },
});

export const picklistRoutes = [lists, items] as const;
