// The duplicate numbers' route (roadmap 3.10): for whoever may correct a report's number, as the request behind it is. Anyone else gets "Page not found".
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { DuplicateNumbersScreen } from './DuplicateNumbersScreen';
import { duplicateNumbersSearch } from './duplicateNumbers';

const duplicates = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/record-numbers/duplicates',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.incidentCorrectNumber),
  validateSearch: duplicateNumbersSearch,
  component: function DuplicateNumbersRoute() {
    return <DuplicateNumbersScreen search={duplicates.useSearch()} />;
  },
});

export const recordNumberRoutes = [duplicates] as const;
