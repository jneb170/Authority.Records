// The narrative templates screen's route (roadmap 2.4). Managed with admin.picklists, as the agency's picklists are:
// anyone else gets "Page not found" (layout/areas.ts); the server refuses the requests itself.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { NarrativeTemplatesScreen } from './NarrativeTemplatesScreen';

const templates = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/narrative-templates',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.adminPicklists),
  component: NarrativeTemplatesScreen,
});

export const narrativeTemplateRoutes = [templates] as const;
