// The Added fields page's route (roadmap 4.11). Managed with admin.config, as the agency's settings are: anyone else gets "Page not
// found" (layout/areas.ts); the server refuses the requests itself, and every agency but the demo's until its reports can hold answers.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { AddedFieldsScreen } from './AddedFieldsScreen';

const addedFields = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/added-fields',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.adminConfig),
  component: AddedFieldsScreen,
});

export const addedFieldRoutes = [addedFields] as const;
