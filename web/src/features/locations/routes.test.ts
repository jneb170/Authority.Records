// Every location route answers "Page not found" to a user who cannot read locations (requireRead, layout/areas.ts):
// the list, a record and a new location. The server still refuses each request on its own.
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { locationDeletion, unlessDeleted } from './api';

// The signed-in layout without the shell (it reads the theme from the window); the guard is the location routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { locationRoutes } = await import('./routes');

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const guard = (route: (typeof locationRoutes)[number], u: CurrentUser) => () =>
  (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser } }) => void)({ context: { user: u } });

describe('the location routes', () => {
  it.each(locationRoutes.map((r) => [(r.options as { path?: string }).path, r] as const))(
    '%s is not found without location.read, and opens with it',
    (_path, route) => {
      let thrown: unknown;
      try {
        guard(route, user('location.write', 'incident.read'))();
      } catch (e) {
        thrown = e;
      }
      expect(isNotFound(thrown)).toBe(true);
      expect(guard(route, user('location.read'))).not.toThrow();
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
