import { expect, it } from 'vitest';
import { nextBatch } from './scanQueue';

const scan = (tag: string, locationId = 'a') => ({ tag, locationId });

it('sends the scans at the front made in one location, each tag once, up to the limit', () => {
  expect(nextBatch([])).toEqual({ count: 0, tags: [] });
  expect(nextBatch([scan('T-1'), scan('T-2'), scan('T-1'), scan('T-3', 'b'), scan('T-4')])).toEqual({
    count: 3,
    tags: ['T-1', 'T-2'],
  });
  expect(nextBatch([scan('T-1'), scan('T-2'), scan('T-3')], 2)).toEqual({ count: 2, tags: ['T-1', 'T-2'] });
});
