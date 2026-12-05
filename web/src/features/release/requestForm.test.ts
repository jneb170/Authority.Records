import { describe, expect, it } from 'vitest';
import { requestSchema, requestValues, toLogBody, toUpdateBody } from './requestForm';
import { testRequest } from './testRelease';

const zone = 'America/Chicago';

describe('the request form', () => {
  it('sends an untouched received time back to the second, and a changed one as the clerk typed it', () => {
    const request = testRequest({ receivedAtUtc: '2026-11-24T15:30:42.5' });
    const values = requestValues(request, zone);
    expect(values.receivedAt).toBe('2026-11-24T09:30');
    expect(toUpdateBody(values, zone, 'r1', request).receivedAt).toBe('2026-11-24T09:30:42-06:00');
    expect(toUpdateBody({ ...values, receivedAt: '2026-11-24T10:00' }, zone, 'r1', request).receivedAt).toBe(
      '2026-11-24T10:00:00-06:00',
    );
  });

  it('ignores a postmark left behind when the channel is no longer mail', () => {
    const values = { ...requestValues(testRequest(), zone), receivedVia: 'Email', postmarkedOn: '2026-11-20' };
    expect(requestSchema(zone).safeParse(values).success).toBe(true);
    expect(toLogBody(values, zone).postmarkedOn).toBeUndefined();
  });
});
