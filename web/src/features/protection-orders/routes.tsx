// The protection order screens' routes. The list's filters, sort and page are search parameters, so a list can be
// bookmarked, shared and restored with Back; nothing about a person is one but a name id. A user who cannot read
// protection orders (the permission missing, or the module switched off) gets "Page not found" on every one of them
// (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { ProtectionOrderListScreen } from './ProtectionOrderListScreen';
import { ProtectionOrderByNumberScreen, ProtectionOrderScreen } from './ProtectionOrderScreen';
import { protectionOrderListSearch, withDefaults } from './listSearch';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.protectionOrderRead);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/protection-orders',
  beforeLoad: readable,
  validateSearch: protectionOrderListSearch,
  component: function ProtectionOrderListRoute() {
    return <ProtectionOrderListScreen params={withDefaults(list.useSearch())} />;
  },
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

export const protectionOrderRoutes = [list, byNumber, detail] as const;
