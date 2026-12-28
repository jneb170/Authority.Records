// Every arrest route answers "Page not found" to a user who cannot read arrests (requireRead, layout/areas.ts): the
// list and a record by id or number. A new arrest needs arrest.write instead, as the classic create page did (classic
// retirement A1, finding 12). The server still refuses each request on its own.
import type { QueryClient } from '@tanstack/react-query';
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { clientWithMySettings } from '../../test/mySettings';

// The signed-in layout without the shell (it reads the theme from the window); the guard is the arrest routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { arrestRoutes } = await import('./routes');

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const guard = (route: (typeof arrestRoutes)[number], u: CurrentUser) => () =>
  (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser; queryClient: QueryClient } }) => void)({
    context: { user: u, queryClient: clientWithMySettings() },
  });
const notFound = (attempt: () => void) => {
  try {
    attempt();
    return false;
  } catch (e) {
    return isNotFound(e);
  }
};

const pathOf = (r: (typeof arrestRoutes)[number]) => (r.options as { path?: string }).path;
const readRoutes = arrestRoutes.filter((r) => pathOf(r) !== '/arrests/new');

describe('the arrest routes', () => {
  it('/arrests/new needs arrest.write, whether or not the role reads arrests, as the classic create does', () => {
    const create = arrestRoutes.find((r) => pathOf(r) === '/arrests/new');
    if (!create) throw new Error('No /arrests/new route');
    expect(notFound(guard(create, user('arrest.write')))).toBe(false);
    expect(notFound(guard(create, user('arrest.read', 'arrest.write')))).toBe(false);
    expect(notFound(guard(create, user('arrest.read', 'incident.read')))).toBe(true);
    expect(notFound(guard(create, user()))).toBe(true);
  });

  it.each(readRoutes.map((r) => [pathOf(r), r] as const))(
    '%s is not found without arrest.read, and opens with it',
    (_path, route) => {
      expect(notFound(guard(route, user('arrest.write', 'incident.read')))).toBe(true);
      expect(notFound(guard(route, user('arrest.read')))).toBe(false);
    },
  );
});
