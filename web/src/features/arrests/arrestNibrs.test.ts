// The arrest as a NIBRS report's owner (classic retirement B11): its report under the arrest's detail key, so every
// change to the arrest reads it again, its routes, and who may change it.
import { vi } from 'vitest';

const calls: { method: string; path: string; options: unknown }[] = [];
vi.mock('../../api/client', () => ({
  api: {
    GET: (path: string, options: unknown) => {
      calls.push({ method: 'GET', path, options });
      return Promise.resolve({ data: {}, response: new Response() });
    },
    PUT: (path: string, options: unknown) => {
      calls.push({ method: 'PUT', path, options });
      return Promise.resolve({ data: undefined, response: new Response(null, { status: 204 }) });
    },
  },
  unwrap: async (f: () => Promise<{ data: unknown }>) => (await f()).data,
}));

const { arrestNibrsOwner, arrestNibrsQuery } = await import('./arrestNibrs');
const { arrestKeys } = await import('./api');

const user = (permissions: string[]) => ({ userId: 'me', permissions }) as never;

describe("an arrest's NIBRS owner", () => {
  beforeEach(() => {
    calls.length = 0;
  });

  it("keeps the report under the arrest's detail key, so the arrest's own save reads it again", () => {
    const key = arrestNibrsQuery('a1').queryKey;
    expect(key.slice(0, arrestKeys.detail('a1').length)).toEqual([...arrestKeys.detail('a1')]);
  });

  it("reads and changes the report through the arrest's routes, the lists through its own", async () => {
    const owner = arrestNibrsOwner('a1', user(['arrest.read']), () => true);
    expect(owner.kind).toBe('Arrest');
    await owner.save({ typeOfArrest: 'O' } as never);
    await owner.setLink('i1', true);
    await (owner.codeLists.queryFn as (c: unknown) => Promise<unknown>)({ signal: undefined });
    expect(calls.map((c) => `${c.method} ${c.path}`)).toEqual([
      'PUT /api/v1/arrests/{id}/nibrs',
      'PUT /api/v1/arrests/{id}/nibrs/links/{incidentId}',
      'GET /api/v1/arrests/nibrs/code-lists',
    ]);
    expect(calls[1]?.options).toMatchObject({
      params: { path: { id: 'a1', incidentId: 'i1' } },
      body: { reportAsArrestee: true },
    });
  });

  it('offers changes only to arrest.write', () => {
    expect(arrestNibrsOwner('a1', user(['arrest.read']), () => true).mayWrite).toBe(false);
    expect(arrestNibrsOwner('a1', user(['arrest.read', 'arrest.write']), () => true).mayWrite).toBe(true);
  });
});
