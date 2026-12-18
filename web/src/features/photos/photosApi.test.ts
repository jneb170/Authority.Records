// A name's and an arrest's photos over their own routes (classic retirement B8c, B11): the cache key each screen
// refreshes, and the route each change goes to.
import { vi } from 'vitest';

const calls: { method: string; path: string; options: unknown }[] = [];
const record =
  (method: string) =>
  (path: string, options: unknown): Promise<{ data: unknown; response: Response }> => {
    calls.push({ method, path, options });
    return Promise.resolve({ data: {}, response: new Response() });
  };
vi.mock('../../api/client', () => ({
  api: { GET: record('GET'), POST: record('POST'), DELETE: record('DELETE') },
  unwrap: async (f: () => Promise<{ data: unknown }>) => (await f()).data,
  postFormWithProgress: (path: string, form: FormData, options: unknown) => {
    calls.push({ method: 'POST form', path, options: { makePrimary: form.get('makePrimary'), options } });
    return Promise.resolve({});
  },
}));

const { photosKey, photosQuery, uploadPhoto, makePrimaryPhoto, removePhoto } = await import('./photosApi');

const name = { kind: 'name', id: 'n1' } as const;
const arrest = { kind: 'arrest', id: 'a1' } as const;

describe('photos of a name or an arrest', () => {
  beforeEach(() => {
    calls.length = 0;
  });

  it("keeps each record's photos under its own area's key", () => {
    expect(photosKey(name)).toEqual(['names', 'mugshots', 'n1']);
    expect(photosKey(arrest)).toEqual(['arrests', 'mugshots', 'a1']);
    expect(photosQuery(arrest).queryKey).toEqual(['arrests', 'mugshots', 'a1']);
  });

  it("reads and changes an arrest's photos through the arrest's routes", async () => {
    await (photosQuery(arrest).queryFn as (c: unknown) => Promise<unknown>)({ signal: undefined });
    await uploadPhoto(arrest, new File(['x'], 'a.png', { type: 'image/png' }), true);
    await makePrimaryPhoto(arrest, 'm1');
    await removePhoto(arrest, 'm2');
    expect(calls.map((c) => `${c.method} ${c.path}`)).toEqual([
      'GET /api/v1/arrests/{id}/mugshots',
      'POST form /api/v1/arrests/a1/mugshots',
      'POST /api/v1/arrests/{id}/mugshots/{mugshotId}/primary',
      'DELETE /api/v1/arrests/{id}/mugshots/{mugshotId}',
    ]);
    expect(calls[1]?.options).toMatchObject({ makePrimary: 'true' });
    expect(calls[2]?.options).toEqual({ params: { path: { id: 'a1', mugshotId: 'm1' } } });
    expect(calls[3]?.options).toEqual({ params: { path: { id: 'a1', mugshotId: 'm2' } } });
  });

  it("keeps a name's photos on the name's routes", async () => {
    await (photosQuery(name).queryFn as (c: unknown) => Promise<unknown>)({ signal: undefined });
    await uploadPhoto(name, new File(['x'], 'a.png', { type: 'image/png' }), false);
    await makePrimaryPhoto(name, 'm1');
    await removePhoto(name, 'm2');
    expect(calls.map((c) => `${c.method} ${c.path}`)).toEqual([
      'GET /api/v1/names/{id}/mugshots',
      'POST form /api/v1/names/n1/mugshots',
      'POST /api/v1/names/{id}/mugshots/{mugshotId}/primary',
      'DELETE /api/v1/names/{id}/mugshots/{mugshotId}',
    ]);
    expect(calls[1]?.options).toMatchObject({ makePrimary: 'false' });
  });
});
