// The NIBRS work queue's route answers "Page not found" to a user without nibrs.report (requireRead, layout/areas.ts),
// says its module is switched off where the session lists it as switched off, and is in the menu only for nibrs.report with a record read.
// The server still refuses each request on its own.
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { visibleNavigation } from '../../layout/navigation';

vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { nibrsRoutes } = await import('./routes');
const [queue, submissions, submission] = nibrsRoutes;

const user = (permissions: string[], switchedOffModules: { key: string; name: string }[] = []) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules }) as unknown as CurrentUser;
const guard = (u: CurrentUser) => () =>
  (queue.options.beforeLoad as unknown as (a: { context: { user: CurrentUser } }) => void)({ context: { user: u } });
const thrownBy = (f: () => void) => {
  try {
    f();
  } catch (e) {
    return e;
  }
  return undefined;
};
const menu = (permissions: string[]) =>
  visibleNavigation(permissions, false)
    .flatMap((s) => s.entries)
    .filter((e) => !e.everyone)
    .map((e) => [e.label, e.to ?? e.href]);

describe('the NIBRS work queue route', () => {
  it('opens with nibrs.report, and is not found without it, whatever records the user reads', () => {
    expect(guard(user(['nibrs.report']))).not.toThrow();
    const thrown = thrownBy(guard(user(['records.read', 'incident.read', 'arrest.read', 'citation.read'])));
    expect(isNotFound(thrown)).toBe(true);
    expect((thrown as { data?: unknown }).data).toBeUndefined();
  });

  it('says its module is switched off where the session lists it so', () => {
    // A switched-off module's permissions are left out of the session, and the module is listed (#331).
    const thrown = thrownBy(guard(user([], [{ key: 'records', name: 'On every record' }])));
    expect(isNotFound(thrown)).toBe(true);
    expect((thrown as { data?: { switchedOff?: { key: string } } }).data?.switchedOff?.key).toBe('records');
  });

  it('is in the menu for nibrs.report with a record read, as a screen of this app', () => {
    expect(menu(['nibrs.report'])).toEqual([['NIBRS submissions', '/nibrs/submissions']]);
    expect(menu(['nibrs.report', 'arrest.read'])).toEqual([
      ['Arrests', '/arrests'],
      ['NIBRS work queue', '/nibrs/queue'],
      ['NIBRS submissions', '/nibrs/submissions'],
    ]);
    expect(menu(['records.read', 'incident.read', 'incident.clear'])).not.toContainEqual([
      'NIBRS work queue',
      '/nibrs/queue',
    ]);
  });
});

describe('the NIBRS submissions routes', () => {
  const guardOf = (route: typeof submissions | typeof submission, u: CurrentUser) => () =>
    (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser } }) => void)({ context: { user: u } });

  it('open with nibrs.report, and are not found without it, nibrs.submit alone included', () => {
    for (const route of [submissions, submission]) {
      expect(guardOf(route, user(['nibrs.report']))).not.toThrow();
      expect(isNotFound(thrownBy(guardOf(route, user(['nibrs.submit', 'incident.read']))))).toBe(true);
    }
  });

  it('are in the menu for nibrs.report, with no record read needed: a submission’s counts name no record', () => {
    expect(menu(['nibrs.report'])).toContainEqual(['NIBRS submissions', '/nibrs/submissions']);
    expect(menu(['nibrs.submit', 'incident.read'])).not.toContainEqual(['NIBRS submissions', '/nibrs/submissions']);
  });
});
