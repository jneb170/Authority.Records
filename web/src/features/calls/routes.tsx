// The calls' routes (roadmap 1G.0 PR 8): the list and a call for call.read, and the import of a day's file for
// interface.review. All belong to the interfaces module; where the agency has switched it off the page says so.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { dropTypedFromAddress, urlSearchWithout } from '../../components/typedSearch';
import { openList } from '../../lists/listSettings';
import { ImportCallsScreen } from '../interfaces/ImportCallsScreen';
import { CallListScreen } from './CallListScreen';
import { CallNotFound, CallScreen } from './CallScreen';
import { callListSearch, withDefaults } from './listSearch';

/** ModuleCatalog.Interfaces: the module an agency can switch off. */
const module = 'interfaces';

const typedKeys = ['q'];

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/calls',
  beforeLoad: ({ context, location }) => {
    requireRead(context.user, Permissions.callRead, module);
    dropTypedFromAddress(location, typedKeys);
    return openList(context.queryClient, location, 'calls');
  },
  validateSearch: urlSearchWithout(callListSearch, typedKeys),
  component: function CallListRoute() {
    return <CallListScreen params={withDefaults(list.useSearch())} />;
  },
});

const importFile = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/calls/import',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.interfaceReview, module),
  // The upload being followed, so its result can be come back to.
  validateSearch: z.object({ batch: z.guid().optional().catch(undefined) }),
  component: function ImportRoute() {
    return <ImportCallsScreen batchId={importFile.useSearch().batch} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/calls/$callId',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.callRead, module),
  component: function CallRoute() {
    const { callId } = detail.useParams();
    // An address that is no id is not asked for: the route takes a GUID, and anything else would read as our error.
    if (!z.guid().safeParse(callId).success) return <CallNotFound />;
    return <CallScreen key={callId} callId={callId} />;
  },
});

export const callRoutes = [list, importFile, detail] as const;
