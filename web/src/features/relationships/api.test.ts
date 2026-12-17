// Each area reads its own relationships route, keyed by area and number, and the areas name the API's record types.
import { QueryClient } from '@tanstack/react-query';
import { vi } from 'vitest';

const gets: { path: string; init: { params: { path: { recordNumber: number } } } }[] = [];
vi.mock('../../api/client', () => ({
  api: {
    GET: (path: string, init: { params: { path: { recordNumber: number } } }) => {
      gets.push({ path, init });
      return Promise.resolve({ data: { source: {}, groups: [] } });
    },
  },
  unwrap: async (call: () => Promise<{ data: unknown }>) => (await call()).data,
}));

const { areaOf, relationshipsQuery } = await import('./api');

it.each(['incidents', 'arrests', 'citations', 'names', 'locations'] as const)(
  '%s reads /api/v1/%s/by-number/{n}/relationships',
  async (area) => {
    gets.length = 0;
    const options = relationshipsQuery(area, 4001);
    expect(options.queryKey).toEqual(['relationships', area, 4001]);
    await new QueryClient().fetchQuery(options);
    expect(gets).toEqual([
      {
        path: `/api/v1/${area}/by-number/{recordNumber}/relationships`,
        init: expect.objectContaining({ params: { path: { recordNumber: 4001 } } }),
      },
    ]);
  },
);

it('maps the API record types to their areas, and nothing else', () => {
  expect(['Incident', 'Arrest', 'Citation', 'Name', 'Location', 'Warrant'].map(areaOf)).toEqual([
    'incidents',
    'arrests',
    'citations',
    'names',
    'locations',
    undefined,
  ]);
});
