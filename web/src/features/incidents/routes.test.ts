// Every incident route answers "Page not found" to a user who cannot read incidents (requireRead, layout/areas.ts): the
// list and a record by id or number. A new incident needs incident.write instead, as the classic create page did (classic
// retirement A1, finding 12). The server still refuses each request on its own.
import type { QueryClient } from '@tanstack/react-query';
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { clientWithMySettings } from '../../test/mySettings';

// The signed-in layout without the shell (it reads the theme from the window); the guard is the incident routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { incidentRoutes } = await import('./routes');

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const guard = (route: (typeof incidentRoutes)[number], u: CurrentUser) => () =>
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

const pathOf = (r: (typeof incidentRoutes)[number]) => (r.options as { path?: string }).path;
const startRoutes = ['/incidents/new', '/incidents/start', '/incidents/start/$typeId'];
const readRoutes = incidentRoutes.filter(
  (r) => !startRoutes.includes(pathOf(r) ?? '') && pathOf(r) !== '/incidents/records-check',
);

describe('the incident routes', () => {
  // The blank report, "What happened?" (roadmap 4.13, E7) and a type's entry page (E9): one rule for all three.
  it.each(startRoutes)(
    '%s needs incident.write, whether or not the role reads incidents, as the classic create does',
    (path) => {
      const create = incidentRoutes.find((r) => pathOf(r) === path);
      if (!create) throw new Error(`No ${path} route`);
      expect(notFound(guard(create, user('incident.write')))).toBe(false);
      expect(notFound(guard(create, user('incident.read', 'incident.write')))).toBe(false);
      expect(notFound(guard(create, user('incident.read', 'arrest.read')))).toBe(true);
      expect(notFound(guard(create, user()))).toBe(true);
    },
  );

  it('reads ?edit=1 on an incident by its number as on the incident itself, and nothing else (classic retirement B4)', () => {
    const search = (path: string) => {
      const route = incidentRoutes.find((r) => pathOf(r) === path);
      if (!route) throw new Error(`No ${path} route`);
      const schema = (route.options as { validateSearch: { parse: (s: unknown) => { edit?: boolean } } })
        .validateSearch;
      return (s: Record<string, unknown>) => schema.parse(s);
    };
    for (const path of ['/incidents/by-number/$recordNumber', '/incidents/$incidentId']) {
      const read = search(path);
      expect(read({ edit: 1 })).toEqual({ edit: true });
      expect(read({ edit: '1' })).toEqual({ edit: true });
      expect(read({ edit: true })).toEqual({ edit: true });
      expect(read({ edit: 'yes' }).edit).toBeUndefined();
      expect(read({ autoModify: true }).edit).toBeUndefined();
    }
  });

  it.each(readRoutes.map((r) => [pathOf(r), r] as const))(
    '%s is not found without incident.read, and opens with it',
    (_path, route) => {
      expect(notFound(guard(route, user('incident.write', 'arrest.read')))).toBe(true);
      expect(notFound(guard(route, user('incident.read')))).toBe(false);
    },
  );

  it('/incidents/records-check exists only while the agency has Records check approved reports, for who may check and read incidents (post-MVP item 14)', async () => {
    const route = incidentRoutes.find((r) => pathOf(r) === '/incidents/records-check');
    if (!route) throw new Error('No /incidents/records-check route');
    const open = async (u: CurrentUser, recordsReviewOn: boolean | undefined) => {
      const queryClient = clientWithMySettings();
      if (recordsReviewOn !== undefined) queryClient.setQueryData(['agency', 'settings'], { recordsReviewOn });
      // With no settings in the cache the read is made, and fails here as it would for a session the server refuses.
      else
        queryClient.setQueryDefaults(['agency', 'settings'], { queryFn: () => Promise.reject(new Error('refused')) });
      try {
        await (
          route.options.beforeLoad as unknown as (a: {
            context: { user: CurrentUser; queryClient: QueryClient };
          }) => Promise<void>
        )({ context: { user: u, queryClient } });
        return 'opens';
      } catch (e) {
        return isNotFound(e) ? 'not found' : 'fails';
      }
    };
    const clerk = user('incident.read', 'incident.records-check');
    expect(await open(clerk, true)).toBe('opens');
    // Off means off.
    expect(await open(clerk, false)).toBe('not found');
    expect(await open(clerk, undefined)).toBe('not found');
    expect(await open(user('incident.read'), true)).toBe('not found');
    expect(await open(user('incident.records-check'), true)).toBe('not found');
  });
});
