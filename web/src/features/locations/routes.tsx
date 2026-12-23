// The Locations screens' routes. The state filter, sort and page are search parameters, so a list view can be
// bookmarked and restored with Back; the typed address filters are kept in the history entry's state, so Back restores
// them too but an address is never in a URL (listSearch.ts). A user who cannot read locations (location.read not in their role) gets "Page not
// found" on every one of them (requireRead, layout/areas.ts), and on the new-location form one who may not create them.
import { createRoute } from '@tanstack/react-router';
import { dropTypedFromAddress, urlSearchWithout, useTypedSearch } from '../../components/typedSearch';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { LocationByNumberScreen } from './LocationByNumberScreen';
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
    return openList(ctx.context.queryClient, ctx.location, 'locations');
  },
  validateSearch: urlSearchWithout(locationListSearch, locationTypedKeys),
  component: function LocationListRoute() {
    const typed = readLocationTyped(useTypedSearch(typedLocationList));
    return <LocationListScreen params={withDefaults({ ...list.useSearch(), ...typed })} />;
  },
});

// A static segment: the router ranks it before $locationId. It needs location.write, as the classic create page did
// (classic retirement A2, finding 12), so it admits exactly the roles /locations/create sends here. location.write is held
// only with location.read (roadmap 1.3, D34), so no role reaches it that cannot read the location it creates.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/new',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.locationWrite),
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

// /locations/by-number/{n}: the address that knows only the record number (the classic pages, the related-records
// screen), replaced by the id route once read. A static segment: the router ranks it before $locationId.
const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/by-number/$recordNumber',
  beforeLoad: readable,
  component: function LocationByNumberRoute() {
    return <LocationByNumberScreen recordNumber={byNumber.useParams().recordNumber} />;
  },
});

export const locationRoutes = [list, create, byNumber, detail] as const;
