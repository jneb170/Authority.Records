// The evidence screens' routes (roadmap 1.11 PRs 9, 10a and 10b). The list's tab, filters, sort and page are search parameters, so a list
// can be bookmarked, shared and restored with Back; they are codes and ids only. A tag may travel in a URL (it is a code on a
// bag, spec "HTTP API"), so a tag's page has an address of its own. A user who cannot read evidence gets "Page not found" on
// every one of them; where the agency has switched the module off, the page says so instead (requireRead with ModuleCatalog's
// key, layout/areas.ts). New modules get React screens only: there is no Blazor evidence page.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { DispositionScreen } from './DispositionScreen';
import { DispositionsScreen } from './DispositionsScreen';
import { dispositionListSearch, dispositionsWithDefaults, newDispositionSearch } from './dispositionSearch';
import { EvidenceListScreen } from './EvidenceListScreen';
import { EvidenceByTagScreen, EvidenceScreen } from './EvidenceScreen';
import { InventoriesScreen } from './InventoriesScreen';
import { InventoryScreen } from './InventoryScreen';
import { LocationsScreen } from './LocationsScreen';
import { MyEvidenceScreen } from './MyEvidenceScreen';
import { NewDispositionScreen } from './NewDispositionScreen';
import { ScanStationScreen } from './ScanStationScreen';
import { inventoryListSearch, inventoryViewSearch, listWithDefaults, viewWithDefaults } from './inventorySearch';
import { evidenceListSearch, withDefaults } from './listSearch';

/** ModuleCatalog.Evidence: the module an agency can switch off. */
const module = 'evidence';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.evidenceRead, module);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence',
  beforeLoad: (ctx) => {
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'evidence');
  },
  validateSearch: evidenceListSearch,
  component: function EvidenceListRoute() {
    return <EvidenceListScreen params={withDefaults(list.useSearch())} />;
  },
});

// Static segments: the router ranks them before $evidenceId.
const mine = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/mine',
  beforeLoad: readable,
  component: MyEvidenceScreen,
});

const scan = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/scan',
  beforeLoad: readable,
  component: ScanStationScreen,
});

const locations = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/locations',
  beforeLoad: readable,
  component: LocationsScreen,
});

const inventories = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/inventories',
  beforeLoad: readable,
  validateSearch: inventoryListSearch,
  component: function InventoriesRoute() {
    return <InventoriesScreen params={listWithDefaults(inventories.useSearch())} />;
  },
});

const inventory = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/inventories/$inventoryId',
  beforeLoad: readable,
  validateSearch: inventoryViewSearch,
  component: function InventoryRoute() {
    const { inventoryId } = inventory.useParams();
    // Keyed by the count: no scan waiting or listed on one count's page carries over to the next.
    return <InventoryScreen key={inventoryId} id={inventoryId} view={viewWithDefaults(inventory.useSearch())} />;
  },
});

const dispositions = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/dispositions',
  beforeLoad: readable,
  validateSearch: dispositionListSearch,
  component: function DispositionsRoute() {
    return <DispositionsScreen params={dispositionsWithDefaults(dispositions.useSearch())} />;
  },
});

// Only who works on evidence asks for its disposal.
const newDisposition = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/dispositions/new',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.evidenceRead, module);
    requireRead(context.user, Permissions.evidenceCustody, module);
  },
  validateSearch: newDispositionSearch,
  component: function NewDispositionRoute() {
    return <NewDispositionScreen tag={newDisposition.useSearch().tag} />;
  },
});

const disposition = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/dispositions/$dispositionId',
  beforeLoad: readable,
  component: function DispositionRoute() {
    const { dispositionId } = disposition.useParams();
    // Keyed by the request: nothing typed on one request's page carries over to the next.
    return <DispositionScreen key={dispositionId} id={dispositionId} />;
  },
});

const byTag = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/by-tag/$tag',
  beforeLoad: readable,
  component: function EvidenceByTagRoute() {
    const { tag } = byTag.useParams();
    return <EvidenceByTagScreen tag={tag} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/evidence/$evidenceId',
  beforeLoad: readable,
  component: function EvidenceRoute() {
    const { evidenceId } = detail.useParams();
    // Keyed by the item: nothing typed or shown on one item's page carries over to the next.
    return <EvidenceScreen key={evidenceId} id={evidenceId} />;
  },
});

export const evidenceRoutes = [
  list,
  mine,
  scan,
  locations,
  inventories,
  inventory,
  dispositions,
  newDisposition,
  disposition,
  byTag,
  detail,
] as const;
