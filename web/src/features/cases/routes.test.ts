// Every case route answers "Page not found" to a user who cannot read cases, or who cannot read incidents: a case shows
// its incident, so the server reads cases only with both (RecordAccess.CanReadCases), and the classic case list asked both
// (classic retirement A2, finding 12; what the requests answer such a role: ClassicRedirectTests). Where the agency
// switched a module off, the not-found page says so (requireRead, layout/areas.ts).
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { isWithheldArea, type SwitchedOffModule } from '../../layout/areas';

// The signed-in layout without the shell (it reads the theme from the window); the guard is the case routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { caseRoutes } = await import('./routes');

const user = (permissions: string[], switchedOffModules: SwitchedOffModule[] = []) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules }) as unknown as CurrentUser;
const refusal = (route: (typeof caseRoutes)[number], u: CurrentUser): unknown => {
  try {
    (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser } }) => void)({ context: { user: u } });
    return undefined;
  } catch (e) {
    return e;
  }
};
const pathOf = (r: (typeof caseRoutes)[number]) => (r.options as { path?: string }).path;

describe('the case routes', () => {
  it.each(caseRoutes.map((r) => [pathOf(r), r] as const))(
    '%s opens only to a user who can read cases and incidents',
    (_path, route) => {
      expect(refusal(route, user(['case.read', 'incident.read']))).toBeUndefined();
      expect(isNotFound(refusal(route, user(['case.read'])))).toBe(true);
      expect(isNotFound(refusal(route, user(['case.read', 'citation.read'])))).toBe(true);
      expect(isNotFound(refusal(route, user(['incident.read', 'case.work'])))).toBe(true);
      expect(isNotFound(refusal(route, user([])))).toBe(true);
    },
  );

  it('says Cases is switched off, and why, where the agency switched Incidents off', () => {
    // A switched-off module takes its permissions from everyone, so neither read is held; the session lists both modules.
    const cases = {
      key: 'cases',
      name: 'Cases',
      dependsOn: 'incidents',
      dependsOnName: 'Incidents',
    } as SwitchedOffModule;
    const incidents = { key: 'incidents', name: 'Incidents' } as SwitchedOffModule;
    const list = caseRoutes.find((r) => pathOf(r) === '/cases');
    if (!list) throw new Error('No /cases route');

    const thrown = refusal(list, user([], [incidents, cases]));

    expect(isNotFound(thrown)).toBe(true);
    const data = (thrown as { data?: unknown }).data;
    expect(isWithheldArea(data) && data.switchedOff.key).toBe('cases');
  });
});
