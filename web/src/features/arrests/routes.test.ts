// Every arrest route answers "Page not found" to a user who cannot read arrests (requireRead, layout/areas.ts): the
// list, a record by id or number, and a new arrest. The server still refuses each request on its own.
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';

// The signed-in layout without the shell (it reads the theme from the window); the guard is the arrest routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { arrestRoutes } = await import('./routes');

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const guard = (route: (typeof arrestRoutes)[number], u: CurrentUser) => () =>
  (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser } }) => void)({ context: { user: u } });

describe('the arrest routes', () => {
  it.each(arrestRoutes.map((r) => [(r.options as { path?: string }).path, r] as const))(
    '%s is not found without arrest.read, and opens with it',
    (_path, route) => {
      let thrown: unknown;
      try {
        guard(route, user('arrest.write', 'incident.read'))();
      } catch (e) {
        thrown = e;
      }
      expect(isNotFound(thrown)).toBe(true);
      expect(guard(route, user('arrest.read'))).not.toThrow();
    },
  );
});
