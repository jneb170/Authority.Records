import { describe, expect, it } from 'vitest';
import { nameLicenceQuery } from './api';

describe('nameLicenceQuery', () => {
  it('keeps the licence number out of the query key', () => {
    const key = nameLicenceQuery({
      seq: 3,
      number: 'TX1234567',
      stateId: 'tx',
      sort: 'num',
      desc: true,
      page: 2,
      size: 25,
    }).queryKey;
    expect(JSON.stringify(key)).not.toContain('TX1234567');
    expect(key).toEqual(['names', 'licence', 3, 'tx', 'num', true, 2, 25]);
  });
});
