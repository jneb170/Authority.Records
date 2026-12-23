// The Arrests screens' routes. Filters, sort and page are search parameters, so a list view can be bookmarked,
// shared and restored with Back. /arrests/by-number/{n} serves links that know the record number (Blazor pages,
// other records) and replaces itself with the id route. A user who cannot read arrests gets "Page not found" on every
// one of them, or "Arrests is switched off" where the agency has switched the module off (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { ArrestByNumberScreen, ArrestScreen } from './ArrestScreen';
import { ArrestCreateScreen } from './ArrestCreateScreen';
import { ArrestListScreen } from './ArrestListScreen';
import { arrestListSearch, arrestTypedKeys, withDefaults } from './listSearch';
import { dropTypedFromAddress, urlSearchWithout } from '../../components/typedSearch';
import { openList } from '../../lists/listSettings';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.arrestRead, 'arrests');

const list = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed text from its address.
    dropTypedFromAddress(ctx.location, arrestTypedKeys);
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'arrests');
  },
  path: '/arrests',
  validateSearch: urlSearchWithout(arrestListSearch, arrestTypedKeys),
  component: function ArrestListRoute() {
    return <ArrestListScreen params={withDefaults(list.useSearch())} />;
  },
});

// A new arrest; ?incident=<id> starts it from that incident (the primary), and goes back there. A static segment,
// ranked before $arrestId. It needs arrest.write, as the classic create page did (classic retirement A1, finding 12): a
// role that may create but not read reaches it, and one that may only read does not.
const newSearch = z.object({ incident: z.string().uuid().optional().catch(undefined) });
const create = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.arrestWrite, 'arrests'),
  path: '/arrests/new',
  validateSearch: newSearch,
  component: function ArrestCreateRoute() {
    const { incident } = create.useSearch();
    return <ArrestCreateScreen incidentId={incident} />;
  },
});

// ?modify=1 starts editing once the arrest is read (the create screen's hand-over, and the classic address's for the
// page's ?autoModify=true).
const detailSearch = z.object({
  modify: z
    .union([z.literal(1), z.literal('1')])
    .optional()
    .catch(undefined),
});

// A static segment: the router ranks it before $arrestId. It carries ?modify=1 on to the arrest (the classic address's
// redirect writes it for the page's ?autoModify=true, classic retirement B11).
const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: readable,
  path: '/arrests/by-number/$recordNumber',
  validateSearch: detailSearch,
  component: function ArrestByNumberRoute() {
    const { recordNumber } = byNumber.useParams();
    const { modify } = byNumber.useSearch();
    return <ArrestByNumberScreen recordNumber={recordNumber} modify={modify !== undefined} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: readable,
  path: '/arrests/$arrestId',
  validateSearch: detailSearch,
  component: function ArrestRoute() {
    const { arrestId } = detail.useParams();
    const { modify } = detail.useSearch();
    return <ArrestScreen id={arrestId} modify={modify !== undefined} />;
  },
});

export const arrestRoutes = [list, byNumber, create, detail] as const;
