// The agency's beats and districts (roadmap 1.12 PR 9): for whoever reads locations, since officers look a boundary up here. What changes them takes
// admin.geofile: the screens leave it out for anyone else, and the server refuses it. Which boundaries are shown is in the URL.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { AreaLayerScreen } from './AreaLayerScreen';
import { AreaLayersScreen } from './AreaLayersScreen';

const layers = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/areas',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.locationRead),
  component: AreaLayersScreen,
});

const layer = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/areas/$layerId',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.locationRead),
  validateSearch: z.object({ version: z.uuid().optional().catch(undefined) }),
  component: function AreaLayerRoute() {
    const { layerId } = layer.useParams();
    // Another layer starts afresh: nothing said about the one before stays.
    return <AreaLayerScreen key={layerId} layerId={layerId} asked={layer.useSearch().version} />;
  },
});

export const geofileRoutes = [layers, layer] as const;
