// The heat map's read (roadmap 2.8) through the real query options: the arrests and citations flags are part of the
// cache key, so toggling one is a new read rather than a stale hit, and they are sent as the query's parameters.
import { expect, it, vi } from 'vitest';

const get = vi.fn();
get.mockResolvedValue({ data: { cells: [] } });
vi.mock('../../api/client', () => ({
  api: { GET: (...args: unknown[]) => get(...args) as unknown },
  unwrap: async (call: () => Promise<{ data: unknown }>) => (await call()).data,
}));

const { analyticsHotSpotsQuery } = await import('./api');

it('keys the read by the flags and sends them as parameters', async () => {
  const keys = [
    analyticsHotSpotsQuery(true).queryKey,
    analyticsHotSpotsQuery(true, true, false).queryKey,
    analyticsHotSpotsQuery(true, false, true).queryKey,
    analyticsHotSpotsQuery(true, true, true).queryKey,
  ];
  expect(new Set(keys.map((k) => JSON.stringify(k))).size).toBe(4);

  const options = analyticsHotSpotsQuery(true, true, false);
  const run = options.queryFn as (c: { signal: AbortSignal }) => Promise<unknown>;
  await run({ signal: new AbortController().signal });
  expect(get).toHaveBeenCalledWith('/api/v1/analytics/hot-spots', {
    signal: expect.any(AbortSignal),
    params: { query: { includeArrests: true, includeCitations: false } },
  });
});

it('is not read until the heat map is switched on', () => {
  expect(analyticsHotSpotsQuery(false).enabled).toBe(false);
  expect(analyticsHotSpotsQuery(true).enabled).toBe(true);
});
