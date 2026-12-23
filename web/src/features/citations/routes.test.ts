// Every citation route answers "Page not found" to a user who cannot read citations (requireRead, layout/areas.ts):
// the list, a record by id and a record by number. The server still refuses each request on its own. And the list's
// search parameters: a bad value falls back to its default, and the description is never one of them.
import type { QueryClient } from '@tanstack/react-query';
import { createRootRoute, isNotFound } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { clientWithMySettings } from '../../test/mySettings';
import { issuedQuery } from './api';
import { citationListSearch, withDefaults } from './listSearch';

// The signed-in layout without the shell (it reads the theme from the window); the guard is the citation routes' own.
vi.mock('../../routes/base', () => ({ signedInRoute: createRootRoute() }));
const { citationRoutes } = await import('./routes');

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const guard = (route: (typeof citationRoutes)[number], u: CurrentUser) => () =>
  (route.options.beforeLoad as unknown as (a: { context: { user: CurrentUser; queryClient: QueryClient } }) => void)({
    context: { user: u, queryClient: clientWithMySettings() },
  });

const pathOf = (r: (typeof citationRoutes)[number]) => (r.options as { path?: string }).path;
const readRoutes = citationRoutes.filter((r) => pathOf(r) !== '/citations/new');

describe('the citation routes', () => {
  it('/citations/new needs citation.write, not citation.read, as the classic create does', () => {
    const create = citationRoutes.find((r) => pathOf(r) === '/citations/new');
    if (!create) throw new Error('No /citations/new route');
    let thrown: unknown;
    try {
      guard(create, user('citation.read', 'incident.read'))();
    } catch (e) {
      thrown = e;
    }
    expect(isNotFound(thrown)).toBe(true);
    expect(guard(create, user('citation.write'))).not.toThrow();
  });

  it.each(readRoutes.map((r) => [pathOf(r), r] as const))(
    '%s is not found without citation.read, and opens with it',
    (_path, route) => {
      let thrown: unknown;
      try {
        guard(route, user('citation.write', 'incident.read', 'arrest.read'))();
      } catch (e) {
        thrown = e;
      }
      expect(isNotFound(thrown)).toBe(true);
      expect(guard(route, user('citation.read'))).not.toThrow();
    },
  );
});

describe('the citation list search', () => {
  it('falls back to the defaults for values it does not know', () => {
    const parsed = citationListSearch.parse({
      from: '27/11/2026',
      to: '2026-11-27',
      issued: 'voided',
      sort: 'ssn',
      desc: 'yes',
      page: 0,
      size: 7,
    });
    expect(withDefaults(parsed)).toEqual({
      from: undefined,
      to: '2026-11-27',
      issued: undefined,
      sort: 'num',
      desc: true,
      page: 1,
      size: 50,
    });
  });

  it('has no place for the description, which rides in the history entry instead', () => {
    const parsed = citationListSearch.parse({ description: 'speeding', q: 'speeding', issued: 'correction' });
    expect(parsed).not.toHaveProperty('description');
    expect(parsed).not.toHaveProperty('q');
    expect(parsed.issued).toBe('correction');
  });

  it('asks the API for issued citations lacking an element under "needs correction"', () => {
    expect(issuedQuery('correction')).toEqual({ isIssued: true, needsCorrection: true });
    expect(issuedQuery('pending')).toEqual({ isIssued: false });
    expect(issuedQuery('issued')).toEqual({ isIssued: true });
    expect(issuedQuery(undefined)).toEqual({});
  });
});
