// The list routes in a real router: an old bookmark or a hand-made link that still carries typed text (?q=Carter) is
// replaced by the same list without it, so the text is neither searched nor carried into later addresses. A schema's
// own parse would not show this: the router merges what validateSearch returns into the address's raw search.
import { createMemoryHistory, createRootRoute, createRouter } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { CurrentUser } from '../auth/session';

const root = vi.hoisted(() => ({ route: undefined as unknown }));
vi.mock('../routes/base', async () => {
  const { createRootRoute: makeRoot } = await import('@tanstack/react-router');
  root.route = makeRoot();
  return { signedInRoute: root.route };
});
const { arrestRoutes } = await import('../features/arrests/routes');
const { nameRoutes } = await import('../features/names/routes');
const { locationRoutes } = await import('../features/locations/routes');
const { vehicleRoutes } = await import('../features/vehicles/routes');
const { searchRoutes } = await import('../features/search/routes');

const user = {
  userId: 'u',
  roles: [],
  permissions: ['arrest.read', 'name.read', 'name.write', 'location.read', 'vehicle.read', 'records.read'],
} as unknown as CurrentUser;

async function open(address: string, as: CurrentUser = user) {
  const tree = (root.route as ReturnType<typeof createRootRoute>).addChildren([
    ...arrestRoutes,
    ...nameRoutes,
    ...locationRoutes,
    ...vehicleRoutes,
    ...searchRoutes,
  ]);
  const router = createRouter({
    routeTree: tree,
    history: createMemoryHistory({ initialEntries: [address] }),
    context: { user: as } as never,
  });
  await router.load();
  const match = router.state.matches.at(-1);
  return {
    href: router.state.location.href,
    search: match?.search as Record<string, unknown>,
    // One entry: the address with the text was replaced (the router replaces on a redirect), not left one Back away.
    entries: router.history.length,
  };
}

describe('a list address that carries typed text', () => {
  it.each([
    ['/arrests?q=Reyes&status=Open', 'Reyes', { status: 'Open' }],
    ['/names?q=Carter&ageMin=18&dobFrom=1990-01-01&type=Person', 'Carter', { type: 'Person' }],
    ['/names/new?last=123-45-6789&dob=1990-01-01&type=Person', '6789', { type: 'Person' }],
    ['/locations?q=15th&city=Plano&zip=75074&place=Hall&sort=city', '15th', { sort: 'city' }],
    ['/vehicles?model=Accord&make=HOND&sort=ModelYear', 'Accord', { make: 'HOND', sort: 'ModelYear' }],
    // The search across the indices (roadmap 1.14): neither the term nor a request to run comes from an address.
    ['/search?term=Venn&run=1&kind=Person', 'Venn', { kind: 'Person' }],
  ])('%s is replaced by the list without it, and nothing typed is read from it', async (address, text, kept) => {
    const { href, search, entries } = await open(address);
    expect(entries).toBe(1);
    expect(href).not.toContain(text);
    expect(href).not.toMatch(/[?&](q|ageMin|dobFrom|last|dob|city|zip|place|model|term|run)=/);
    expect(search).toMatchObject(kept);
    for (const key of ['q', 'ageMin', 'dobFrom', 'last', 'dob', 'city', 'zip', 'place', 'model', 'term', 'run'])
      expect(search[key]).toBeUndefined();
  });

  it('is cleaned for a user who may not open the list too, before "Page not found"', async () => {
    const { href, entries } = await open('/names?q=Carter&type=Person', {
      ...user,
      permissions: ['arrest.read'],
    } as CurrentUser);
    expect(entries).toBe(1);
    expect(href).not.toContain('Carter');
  });

  it('leaves an address with codes, sort and page alone', async () => {
    const { href } = await open('/names?type=Person&sort=num&page=2');
    expect(href).toMatch(/type=Person/);
    expect(href).toMatch(/page=2/);
  });
});
