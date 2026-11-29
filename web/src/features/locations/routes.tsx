// The Locations screens' routes. The state filter, sort and page are search parameters, so a list view can be
// bookmarked and restored with Back; the typed address filters are kept in the history entry's state, so Back restores
// them too but an address is never in a URL (listSearch.ts). A user who cannot read locations (location.read not in their role) gets "Page not
// found" on every one of them (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { dropTypedFromAddress, urlSearchWithout, useTypedSearch } from '../../components/typedSearch';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { LocationListScreen } from './LocationListScreen';
import { LocationNewScreen } from './LocationNewScreen';
import { LocationScreen } from './LocationScreen';
import {
  locationListSearch,
  locationTypedKeys,
  readLocationTyped,
  typedLocationList,
  withDefaults,
} from './listSearch';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.locationRead);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations',
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed text from its address.
    dropTypedFromAddress(ctx.location, locationTypedKeys);
    readable(ctx);
  },
  validateSearch: urlSearchWithout(locationListSearch, locationTypedKeys),
  component: function LocationListRoute() {
    const typed = readLocationTyped(useTypedSearch(typedLocationList));
    return <LocationListScreen params={withDefaults({ ...list.useSearch(), ...typed })} />;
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
