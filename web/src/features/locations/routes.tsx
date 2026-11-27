// The Locations screens' routes. Filters, sort and page are search parameters, so a list view can be bookmarked,
// shared and restored with Back. A user who cannot read locations (location.read not in their role) gets "Page not
// found" on every one of them (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { LocationListScreen } from './LocationListScreen';
import { LocationNewScreen } from './LocationNewScreen';
import { LocationScreen } from './LocationScreen';
import { locationListSearch, withDefaults } from './listSearch';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.locationRead);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations',
  beforeLoad: readable,
  validateSearch: locationListSearch,
  component: function LocationListRoute() {
    return <LocationListScreen params={withDefaults(list.useSearch())} />;
  },
});

// A static segment: the router ranks it before $locationId.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/new',
  beforeLoad: readable,
  component: LocationNewScreen,
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/$locationId',
  beforeLoad: readable,
  component: function LocationRoute() {
    const { locationId } = detail.useParams();
    return <LocationScreen id={locationId} />;
  },
});

export const locationRoutes = [list, create, detail] as const;
