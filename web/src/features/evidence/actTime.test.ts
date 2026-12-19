// When a custody act happened (D8): blank is now; a time typed is checked first on the agency's clock, the server decides.
import { describe, expect, it } from 'vitest';
import { checkActTime, needsOccurrence, occurredAtIso, todayIn } from './actTime';

const zone = 'America/Chicago';
const modes = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } as const;
// 19 Dec 2026, 18:00 in Chicago (CST, UTC-6).
const now = Date.UTC(2026, 11, 20, 0, 0);

describe('checkActTime', () => {
  it('takes a blank time as now, and a recent one with no reason', () => {
    expect(checkActTime('', '', '', zone, modes, now)).toBeUndefined();
    expect(checkActTime('2026-12-19T17:50', '', '', zone, modes, now)).toBeUndefined();
  });

  it('asks for a reason for a late entry, more than 15 minutes before now', () => {
    expect(checkActTime('2026-12-19T17:40', '', '', zone, modes, now)).toEqual({
      field: 'reason',
      message: expect.stringMatching(/more than 15 minutes/),
    });
    expect(checkActTime('2026-12-19T17:40', '', 'Paper hand-off', zone, modes, now)).toBeUndefined();
  });

  it('refuses a time in the future, past the current minute', () => {
    expect(checkActTime('2026-12-19T18:01', '', '', zone, modes, now)).toMatchObject({ field: 'when' });
  });

  it('refuses a time the clocks skipped, and asks which of a repeated hour', () => {
    expect(checkActTime('2026-03-08T02:30', '', 'late', zone, modes, now)).toMatchObject({
      field: 'when',
      message: expect.stringMatching(/does not exist/),
    });
    expect(needsOccurrence('2026-11-01T01:30', zone, modes)).toBe(true);
    expect(checkActTime('2026-11-01T01:30', '', 'late', zone, modes, now)).toMatchObject({ field: 'whenChoice' });
    expect(checkActTime('2026-11-01T01:30', 'later', 'late', zone, modes, now)).toBeUndefined();
  });
});

describe('occurredAtIso and todayIn', () => {
  it('sends the time typed as an instant with its offset, and nothing for now', () => {
    expect(occurredAtIso('2026-12-19T14:30', '', zone, modes)).toBe('2026-12-19T14:30:00-06:00');
    expect(occurredAtIso('', '', zone, modes)).toBeUndefined();
  });

  it('gives the agency’s date, which is still the day before for hours after UTC midnight', () => {
    expect(todayIn(zone, now)).toBe('2026-12-19');
  });
});
