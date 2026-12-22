// The interface engine's routes (roadmap 1G.0 PR 6), under Admin, Interfaces: the agency's connections, the connector
// catalog and one connection. For holders of interface.read; anyone else gets "Page not found", and where the agency has
// switched the module off the page says so (requireRead with ModuleCatalog's key, layout/areas.ts). React only: there is no
// classic interfaces page.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { CatalogScreen } from './CatalogScreen';
import { ConnectionNotFound, ConnectionScreen } from './ConnectionScreen';
import { InterfacesScreen } from './InterfacesScreen';
import { interfacesSearch } from './listSearch';

/** ModuleCatalog.Interfaces: the module an agency can switch off. */
const module = 'interfaces';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.interfaceRead, module);

const home = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces',
  beforeLoad: readable,
  validateSearch: interfacesSearch,
  component: function InterfacesRoute() {
    return <InterfacesScreen includeRetired={home.useSearch().retired === true} />;
  },
});

const catalog = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/catalog',
  beforeLoad: readable,
  component: CatalogScreen,
});

const connection = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId',
  beforeLoad: readable,
  component: function ConnectionRoute() {
    const { connectionId } = connection.useParams();
    // An address that is no id is not asked for: the route takes a GUID, and anything else would read as our error.
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <ConnectionScreen key={connectionId} connectionId={connectionId} />;
  },
});

export const interfaceRoutes = [home, catalog, connection] as const;
