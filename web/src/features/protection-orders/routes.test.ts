// Every protection order route answers "Page not found" to a user who cannot read orders (requireRead,
// layout/areas.ts), and says the module is switched off where the agency has switched it off; entering an order also
// needs protection-order.write and name.read. The server still refuses each request on its own.
import type { QueryClient } from '@tanstack/react-query';
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { clientWithMySettings } from '../../test/mySettings';

vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { protectionOrderRoutes } = await import('./routes');

const user = (permissions: string[], switchedOffModules: { key: string; name: string }[] = []) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules }) as unknown as CurrentUser;
const guard = (route: (typeof protectionOrderRoutes)[number], u: CurrentUser) => () =>
  (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser; queryClient: QueryClient } }) => void)({
    context: { user: u, queryClient: clientWithMySettings() },
  });
const thrownBy = (f: () => void) => {
  try {
    f();
  } catch (e) {
    return e;
  }
  return undefined;
};
const path = (r: (typeof protectionOrderRoutes)[number]) => (r.options as { path?: string }).path;
const writer = ['protection-order.read', 'protection-order.write', 'name.read'];

describe('the protection order routes', () => {
  it.each(protectionOrderRoutes.map((r) => [path(r), r] as const))(
    '%s is not found without protection-order.read, and opens with what it needs',
    (_path, route) => {
      expect(isNotFound(thrownBy(guard(route, user(['protection-order.write', 'name.read']))))).toBe(true);
      expect(guard(route, user(writer))).not.toThrow();
    },
  );

  it.each(protectionOrderRoutes.map((r) => [path(r), r] as const))(
    '%s says the module is switched off where it is',
    (_path, route) => {
      const thrown = thrownBy(guard(route, user([], [{ key: 'protection-orders', name: 'Protection orders' }])));
      expect(isNotFound(thrown)).toBe(true);
      expect((thrown as { data?: { switchedOff?: { key: string } } }).data?.switchedOff?.key).toBe('protection-orders');
    },
  );

  it('enters an order only with write and name.read as well', () => {
    const create = protectionOrderRoutes.find((r) => path(r) === '/protection-orders/new');
    if (!create) throw new Error('No new-order route.');
    expect(isNotFound(thrownBy(guard(create, user(['protection-order.read', 'name.read']))))).toBe(true);
    expect(isNotFound(thrownBy(guard(create, user(['protection-order.read', 'protection-order.write']))))).toBe(true);
  });
});
