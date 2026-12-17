// The Relationships routes (classic retirement B3) answer "Page not found" to a user who cannot read the record's type,
// as the record's own screen does and as the classic pages' policies did (the redirects keep those: ClassicRedirects.cs),
// and to one without records.read, which the relationships request needs. A module the agency switched off says so.
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';

vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { relationshipRoutes } = await import('./routes');

type Route = (typeof relationshipRoutes)[number];
const user = (permissions: string[], switchedOffModules: unknown[] = []) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules }) as unknown as CurrentUser;
const refusal = (route: Route, u: CurrentUser): unknown => {
  try {
    (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser } }) => void)({ context: { user: u } });
    return undefined;
  } catch (e) {
    return e;
  }
};
const pathOf = (r: Route) => (r.options as { path?: string }).path;

const cases = [
  ['/incidents/by-number/$recordNumber/relationships', 'incident.read'],
  ['/arrests/by-number/$recordNumber/relationships', 'arrest.read'],
  ['/citations/by-number/$recordNumber/relationships', 'citation.read'],
  ['/names/by-number/$recordNumber/relationships', 'name.read'],
  ['/locations/by-number/$recordNumber/relationships', 'location.read'],
] as const;

describe('the Relationships routes', () => {
  it('are one per record type', () => {
    expect(relationshipRoutes.map(pathOf)).toEqual(cases.map(([path]) => path));
  });

  it.each(cases)('%s opens for a reader of its type with records.read, and is not found otherwise', (path, read) => {
    const route = relationshipRoutes.find((r) => pathOf(r) === path);
    if (!route) throw new Error(`No ${path} route`);
    expect(refusal(route, user([read, 'records.read']))).toBeUndefined();
    expect(isNotFound(refusal(route, user([read])))).toBe(true);
    expect(isNotFound(refusal(route, user(['records.read'])))).toBe(true);
    expect(isNotFound(refusal(route, user([])))).toBe(true);
  });

  it('says a switched-off module is switched off', () => {
    const route = relationshipRoutes.find((r) => pathOf(r)?.startsWith('/arrests/'));
    if (!route) throw new Error('No arrest route');
    const off = { key: 'arrests', name: 'Arrests' };
    const e = refusal(route, user(['records.read'], [off])) as { data?: { switchedOff?: unknown } };
    expect(isNotFound(e)).toBe(true);
    expect(e.data?.switchedOff).toEqual(off);
  });
});
