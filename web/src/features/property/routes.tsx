// The property index's routes (roadmap 1.10). Filters, sort and page are search parameters, so a list view can be
// bookmarked, shared and restored with Back. A serial or owner-applied number is never one of them: it is searched
// with a POST and kept in the screen's state (SerialSearch.tsx). A user who cannot read property gets "Page not found"
// on every one of them (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission } from '../../auth/session';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { PropertyCreateScreen } from './PropertyCreateScreen';
import { PropertyListScreen } from './PropertyListScreen';
import { PropertyScreen } from './PropertyScreen';
import { propertyListSearch, withDefaults } from './listSearch';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.propertyRead);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/property',
  beforeLoad: (ctx) => {
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'property');
  },
  validateSearch: propertyListSearch,
  component: function PropertyListRoute() {
    return <PropertyListScreen params={withDefaults(list.useSearch())} />;
  },
});

// A static segment: the router ranks it before $propertyId. Open to a role that may add property without reading the
// index too (agencies edit their roles): the server then answers the record number only, which the screen says.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/property/new',
  beforeLoad: ({ context }) => {
    if (!hasPermission(context.user, Permissions.propertyWrite)) requireRead(context.user, Permissions.propertyRead);
  },
  component: PropertyCreateScreen,
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/property/$propertyId',
  beforeLoad: readable,
  component: function PropertyRoute() {
    const { propertyId } = detail.useParams();
    return <PropertyScreen id={propertyId} />;
  },
});

export const propertyRoutes = [list, create, detail] as const;
