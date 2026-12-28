// Every warrant route answers "Page not found" to a user who cannot read warrants (requireRead, layout/areas.ts), and
// says the module is switched off where the agency has switched it off; entering a warrant also needs warrant.write and
// name.read. An address that carries a typed number loses it at once. The server still refuses each request on its own.
import type { QueryClient } from '@tanstack/react-query';
import { createRootRoute, isNotFound, isRedirect } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { clientWithMySettings } from '../../test/mySettings';

vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { warrantRoutes } = await import('./routes');

const user = (permissions: string[], switchedOffModules: { key: string; name: string }[] = []) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules }) as unknown as CurrentUser;
type Guarded = (a: {
  context: { user: CurrentUser; queryClient: QueryClient };
  location?: { pathname: string; search: object };
}) => void;
const guard =
  (route: (typeof warrantRoutes)[number], u: CurrentUser, search: object = {}) =>
  () =>
    (route.options.beforeLoad as unknown as Guarded)({
      context: { user: u, queryClient: clientWithMySettings() },
      location: { pathname: path(route) ?? '/', search },
    });
const thrownBy = (f: () => void) => {
  try {
    f();
  } catch (e) {
    return e;
  }
  return undefined;
};
const path = (r: (typeof warrantRoutes)[number]) => (r.options as { path?: string }).path;
const writer = ['warrant.read', 'warrant.write', 'name.read'];

describe('the warrant routes', () => {
  it.each(warrantRoutes.map((r) => [path(r), r] as const))(
    '%s is not found without warrant.read, and opens with what it needs',
    (_path, route) => {
      expect(isNotFound(thrownBy(guard(route, user(['warrant.write', 'name.read']))))).toBe(true);
      expect(guard(route, user(writer))).not.toThrow();
    },
  );

  it.each(warrantRoutes.map((r) => [path(r), r] as const))(
    '%s says the module is switched off where it is',
    (_p, route) => {
      const thrown = thrownBy(guard(route, user([], [{ key: 'warrants', name: 'Warrants' }])));
      expect(isNotFound(thrown)).toBe(true);
      expect((thrown as { data?: { switchedOff?: { key: string } } }).data?.switchedOff?.key).toBe('warrants');
    },
  );

  it('enters a warrant only with write and name.read as well', () => {
    const create = warrantRoutes.find((r) => path(r) === '/warrants/new');
    if (!create) throw new Error('No new-warrant route.');
    expect(isNotFound(thrownBy(guard(create, user(['warrant.read', 'name.read']))))).toBe(true);
    expect(isNotFound(thrownBy(guard(create, user(['warrant.read', 'warrant.write']))))).toBe(true);
  });

  it('takes a typed number out of the list address, even for a user who may not open the list', () => {
    const list = warrantRoutes.find((r) => path(r) === '/warrants');
    if (!list) throw new Error('No list route.');
    expect(isRedirect(thrownBy(guard(list, user(writer), { q: 'CPF-2026-0042', status: 'Active' })))).toBe(true);
    expect(isRedirect(thrownBy(guard(list, user([]), { q: 'CPF-2026-0042' })))).toBe(true);
    expect(guard(list, user(writer), { status: 'Active' })).not.toThrow();
  });
});
