// Each administration route answers "Page not found" to a user with none of the permissions its requests need (R23): the structure to
// admin.org, personnel and a person to whoever manages the structure or the users or reviews access, the modules and the settings by
// role to admin.roles, and the roles to admin.roles or, to be read, audit.read. The server refuses the requests on its own; this pins
// that the screens are not opened to the wrong holder.
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';

// The signed-in layout without the shell; the guards are the admin routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { adminRoutes } = await import('./routes');

type AdminRoute = (typeof adminRoutes)[number];
const user = (permissions: string[]) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules: [] }) as unknown as CurrentUser;
const refusal = (route: AdminRoute, u: CurrentUser): unknown => {
  try {
    (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser } }) => void)({ context: { user: u } });
    return undefined;
  } catch (e) {
    return e;
  }
};
const pathOf = (r: AdminRoute) => (r.options as { path?: string }).path ?? '';

const needs: Record<string, string[]> = {
  '/admin/units': ['admin.org'],
  '/admin/shifts': ['admin.org'],
  '/admin/personnel': ['admin.org', 'audit.read'],
  '/admin/personnel/$userId': ['admin.org', 'admin.users', 'audit.read'],
  '/admin/modules': ['admin.roles'],
  '/admin/roles': ['admin.roles', 'audit.read'],
  '/admin/roles/new': ['admin.roles'],
  '/admin/roles/$role': ['admin.roles', 'audit.read'],
  '/admin/roles/settings': ['admin.roles'],
};

describe('the administration routes', () => {
  it('are the ones this test knows', () => {
    expect(adminRoutes.map(pathOf).sort()).toEqual(Object.keys(needs).sort());
  });

  it.each(adminRoutes.map((r) => [pathOf(r), r] as const))(
    '%s opens to the holder of any of its permissions, and to nobody else',
    (path, route) => {
      const permissions = needs[path] as string[];
      for (const permission of permissions) expect(refusal(route, user([permission]))).toBeUndefined();
      // Every other administration permission, without these, is "Page not found".
      const others = [
        'admin.org',
        'admin.roles',
        'admin.users',
        'admin.config',
        'record.restrict',
        'audit.read',
        'config.read',
      ].filter((p) => !permissions.includes(p));
      expect(isNotFound(refusal(route, user(others)))).toBe(true);
    },
  );
});
