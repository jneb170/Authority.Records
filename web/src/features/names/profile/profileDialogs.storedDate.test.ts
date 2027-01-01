import { describe, expect, it } from 'vitest';
import { checkItem } from './profileDialogs';

describe('checkItem on a correction', () => {
  it('passes a future date the row already holds, and no other', () => {
    const stored = { locationId: 'l', fromDate: '2026-03-02', toDate: '' };
    expect(checkItem('addresses', stored, '2026-03-01', stored).fromDate).toBeUndefined();
    expect(checkItem('addresses', stored, '2026-03-01').fromDate).toBeDefined();
    expect(checkItem('addresses', { ...stored, fromDate: '2026-03-03' }, '2026-03-01', stored).fromDate).toBeDefined();
  });
});
