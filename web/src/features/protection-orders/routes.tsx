// The protection order screens' routes. The list's filters, sort and page are search parameters, so a list can be
// bookmarked, shared and restored with Back; nothing about a person is one but a name id. A user who cannot read
// protection orders gets "Page not found" on every one of them; where the agency has switched the module off, the page
// says so instead (requireRead with ModuleCatalog's key, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { ProtectionOrderCreateScreen } from './ProtectionOrderCreateScreen';
import { ProtectionOrderListScreen } from './ProtectionOrderListScreen';
import { ProtectionOrderByNumberScreen, ProtectionOrderScreen } from './ProtectionOrderScreen';
import { protectionOrderListSearch, withDefaults } from './listSearch';

/** ModuleCatalog.ProtectionOrders: the module an agency can switch off. */
const module = 'protection-orders';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.protectionOrderRead, module);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/protection-orders',
  beforeLoad: (ctx) => {
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'protection-orders');
  },
  validateSearch: protectionOrderListSearch,
  component: function ProtectionOrderListRoute() {
    return <ProtectionOrderListScreen params={withDefaults(list.useSearch())} />;
  },
});

// Entering an order needs protection-order.write, read (to open what was entered) and name.read (its parties are chosen
// from the name index; the server refuses without it); anyone else gets "Page not found". A static segment, ranked
// before $orderId.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/protection-orders/new',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.protectionOrderRead, module);
    requireRead(context.user, Permissions.protectionOrderWrite);
    requireRead(context.user, Permissions.nameRead);
  },
  component: ProtectionOrderCreateScreen,
});

// A static segment: the router ranks it before $orderId. The audit log links to an order by its record number.
const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/protection-orders/by-number/$recordNumber',
  beforeLoad: readable,
  component: function ProtectionOrderByNumberRoute() {
    const { recordNumber } = byNumber.useParams();
    return <ProtectionOrderByNumberScreen recordNumber={recordNumber} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/protection-orders/$orderId',
  beforeLoad: readable,
  component: function ProtectionOrderRoute() {
    const { orderId } = detail.useParams();
    return <ProtectionOrderScreen id={orderId} />;
  },
});

export const protectionOrderRoutes = [list, create, byNumber, detail] as const;
