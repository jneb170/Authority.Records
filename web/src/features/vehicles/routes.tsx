// The vehicle index's routes (roadmap 1.9). Codes, model years, sort and page are search parameters, so a list view can
// be bookmarked, shared and restored with Back; the model is typed text, kept in the history entry's state, never the
// address. A VIN, plate or owner-applied number is never either: it is searched with a POST and kept in the screen's
// state (VehicleSearch.tsx, D21). A user who cannot read vehicles gets "Page not found" on every one of them
// (requireRead, layout/areas.ts), with the reason when the agency switched the module off.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission } from '../../auth/session';
import { requireRead } from '../../layout/areas';
import { dropTypedFromAddress, urlSearchWithout, useTypedSearch } from '../../components/typedSearch';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { VehicleCreateScreen } from './VehicleCreateScreen';
import { VehicleListScreen } from './VehicleListScreen';
import { VehicleScreen } from './VehicleScreen';
import { readVehicleTyped, typedVehicleList, vehicleListSearch, vehicleTypedKeys, withDefaults } from './listSearch';

/** The vehicles module's key (ModuleCatalog). */
export const vehiclesModule = 'vehicles';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.vehicleRead, vehiclesModule);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/vehicles',
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed text from its address.
    dropTypedFromAddress(ctx.location, vehicleTypedKeys);
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'vehicles');
  },
  validateSearch: urlSearchWithout(vehicleListSearch, vehicleTypedKeys),
  component: function VehicleListRoute() {
    const search = list.useSearch();
    const typed = readVehicleTyped(useTypedSearch(typedVehicleList));
    return <VehicleListScreen params={withDefaults({ ...search, ...typed })} />;
  },
});

// A static segment: the router ranks it before $vehicleId. Open to a role that may add vehicles without reading the
// index too (agencies edit their roles): the server then answers the record number only, which the screen says.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/vehicles/new',
  beforeLoad: ({ context }) => {
    if (!hasPermission(context.user, Permissions.vehicleWrite))
      requireRead(context.user, Permissions.vehicleRead, vehiclesModule);
  },
  component: VehicleCreateScreen,
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/vehicles/$vehicleId',
  beforeLoad: readable,
  component: function VehicleRoute() {
    const { vehicleId } = detail.useParams();
    return <VehicleScreen id={vehicleId} />;
  },
});

export const vehicleRoutes = [list, create, detail] as const;
