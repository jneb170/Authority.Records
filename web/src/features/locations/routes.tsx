// The Locations screens' routes. Filters, sort and page are search parameters, so a list view can be bookmarked,
// shared and restored with Back.
import { createRoute } from '@tanstack/react-router';
import { signedInRoute } from '../../routes/base';
import { LocationListScreen } from './LocationListScreen';
import { LocationNewScreen } from './LocationNewScreen';
import { LocationScreen } from './LocationScreen';
import { locationListSearch, withDefaults } from './listSearch';

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations',
  validateSearch: locationListSearch,
  component: function LocationListRoute() {
    return <LocationListScreen params={withDefaults(list.useSearch())} />;
  },
});

// A static segment: the router ranks it before $locationId.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/new',
  component: LocationNewScreen,
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/$locationId',
  component: function LocationRoute() {
    const { locationId } = detail.useParams();
    return <LocationScreen id={locationId} />;
  },
});

export const locationRoutes = [list, create, detail] as const;
