// Each administration route answers "Page not found" to a user without the permission its requests need (R23): the
// structure, personnel and a person's unit assignments to admin.org, the modules, the roles and the settings by role to admin.roles. The server refuses the
// requests on its own; this pins that the screens are not opened to the wrong holder.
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

const needs: Record<string, string> = {
  '/admin/units': 'admin.org',
  '/admin/shifts': 'admin.org',
  '/admin/personnel': 'admin.org',
  '/admin/personnel/$userId': 'admin.org',
  '/admin/modules': 'admin.roles',
  '/admin/roles': 'admin.roles',
  '/admin/roles/new': 'admin.roles',
  '/admin/roles/$role': 'admin.roles',
  '/admin/roles/settings': 'admin.roles',
};

describe('the administration routes', () => {
  it('are the ones this test knows', () => {
    expect(adminRoutes.map(pathOf).sort()).toEqual(Object.keys(needs).sort());
  });

  it.each(adminRoutes.map((r) => [pathOf(r), r] as const))(
    '%s opens only to the holder of its permission',
    (path, route) => {
      const permission = needs[path] as string;
      expect(refusal(route, user([permission]))).toBeUndefined();
      // Every other administration permission, without this one, is "Page not found".
      const others = [
        'admin.org',
        'admin.roles',
        'admin.users',
        'admin.config',
        'record.restrict',
        'audit.read',
        'config.read',
      ].filter((p) => p !== permission);
      expect(isNotFound(refusal(route, user(others)))).toBe(true);
    },
  );
});
