// The Entry types screen's route (roadmap 4.13, entry by type, E6). Managed with admin.picklists, as narrative templates are:
// anyone else gets "Page not found" (layout/areas.ts); the server refuses the requests itself.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { EntryTypesScreen } from './EntryTypesScreen';

const entryTypes = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/entry-types',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.adminPicklists),
  component: EntryTypesScreen,
});

export const entryTypeRoutes = [entryTypes] as const;
