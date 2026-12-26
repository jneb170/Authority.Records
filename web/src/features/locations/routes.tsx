// The Locations screens' routes. The state, kind and area filters, sort and page are search parameters, so a list view can be
// bookmarked and restored with Back; the typed address filters are kept in the history entry's state, so Back restores
// them too but an address is never in a URL (listSearch.ts). A user who cannot read locations (location.read not in their role) gets "Page not
// found" on every one of them (requireRead, layout/areas.ts), and on the new-location form one who may not create them.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { dropTypedFromAddress, urlSearchWithout, useTypedSearch } from '../../components/typedSearch';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { LocationByNumberScreen } from './LocationByNumberScreen';
import { LocationListScreen } from './LocationListScreen';
import { LocationNewScreen } from './LocationNewScreen';
import { LocationReviewScreen } from './LocationReviewScreen';
import { LocationScreen } from './LocationScreen';
import {
  locationListSearch,
  locationTypedKeys,
  readLocationTyped,
  typedLocationList,
  withDefaults,
} from './listSearch';
import { reviewSearch } from './reviewReasons';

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

// The review queue (roadmap 1.12, D28): static, as /locations/new is, and for location.write, as the request behind it is.
const review = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/review',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.locationWrite),
  validateSearch: reviewSearch,
  component: function LocationReviewRoute() {
    return <LocationReviewScreen search={review.useSearch()} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/locations/$locationId',
  beforeLoad: readable,
  // From the review queue: the hazard notes that are out of view are listed from the start.
  validateSearch: z.object({ notes: z.literal('past').optional().catch(undefined) }),
  component: function LocationRoute() {
    const { locationId } = detail.useParams();
    return <LocationScreen id={locationId} showPastNotes={detail.useSearch().notes === 'past'} />;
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

export const locationRoutes = [list, create, review, byNumber, detail] as const;
