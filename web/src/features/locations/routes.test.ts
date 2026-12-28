// Every location route answers "Page not found" to a user who cannot read locations (requireRead, layout/areas.ts): the
// list and a record. A new location needs location.write instead, as the classic create page did (classic retirement A2,
// finding 12), and so does the review queue, as its request does. The server still refuses each request on its own.
import type { QueryClient } from '@tanstack/react-query';
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { clientWithMySettings } from '../../test/mySettings';
import { locationDeletion, unlessDeleted } from './api';

// The signed-in layout without the shell (it reads the theme from the window); the guard is the location routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { locationRoutes } = await import('./routes');

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const guard = (route: (typeof locationRoutes)[number], u: CurrentUser) => () =>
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
const pathOf = (r: (typeof locationRoutes)[number]) => (r.options as { path?: string }).path;
const writeRoutes = ['/locations/new', '/locations/review'];
const readRoutes = locationRoutes.filter((r) => !writeRoutes.includes(pathOf(r) ?? ''));

describe('the location routes', () => {
  it.each(writeRoutes)('%s needs location.write', (path) => {
    const create = locationRoutes.find((r) => pathOf(r) === path);
    if (!create) throw new Error(`No ${path} route`);
    expect(notFound(guard(create, user('location.read', 'location.write')))).toBe(false);
    // The guard decides by write alone, as the redirect's policy does (ClassicRedirectTests).
    expect(notFound(guard(create, user('location.write')))).toBe(false);
    // A reader who may not create is not let in, as /locations/create did not let them in.
    expect(notFound(guard(create, user('location.read', 'incident.write')))).toBe(true);
    // A role stored with write and no read holds neither (roadmap 1.3, D34), so its session lists neither: refused.
    expect(notFound(guard(create, user()))).toBe(true);
  });

  it.each(readRoutes.map((r) => [pathOf(r), r] as const))(
    '%s is not found without location.read, and opens with it',
    (_path, route) => {
      expect(notFound(guard(route, user('location.write', 'incident.read')))).toBe(true);
      expect(notFound(guard(route, user('location.read')))).toBe(false);
    },
  );
});

describe('reads of a location being deleted', () => {
  it('are decided when a fetch would start, so a delete begun after the last render still stops them', () => {
    const enabled = unlessDeleted('loc-1');
    expect(enabled()).toBe(true);
    locationDeletion.begin('loc-1');
    expect(enabled()).toBe(false);
    expect(unlessDeleted('loc-2')()).toBe(true);
    locationDeletion.end('loc-1');
    expect(enabled()).toBe(true);
  });
});
