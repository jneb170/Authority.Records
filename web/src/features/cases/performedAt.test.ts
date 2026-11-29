import { addDays, checkPerformed, needsOccurrence, performedIso } from './performedAt';

const zone = 'America/Chicago';
const ask = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } as const;
const now = Date.UTC(2026, 10, 27, 18, 0); // 12:00 in Chicago

describe('"done on"', () => {
  it('sends the wall-clock time with its offset in the agency zone', () => {
    expect(performedIso('2026-11-27T09:15', '', zone, ask)).toBe('2026-11-27T09:15:00-06:00');
    expect(checkPerformed('2026-11-27T09:15', '', zone, ask, now)).toBeUndefined();
  });

  it('refuses a time after now, as the classic field', () => {
    expect(checkPerformed('2026-11-27T12:01', '', zone, ask, now)?.message).toBe('It cannot be in the future.');
    expect(checkPerformed('2026-11-27T12:00', '', zone, ask, now)).toBeUndefined();
  });

  it('asks which of the repeated hour is meant where the agency asks, and sends the one chosen', () => {
    const repeated = '2026-11-01T01:30';
    expect(needsOccurrence(repeated, zone, ask)).toBe(true);
    expect(checkPerformed(repeated, '', zone, ask, now)?.field).toBe('whenChoice');
    expect(performedIso(repeated, 'earlier', zone, ask)).toBe('2026-11-01T01:30:00-05:00');
    expect(performedIso(repeated, 'later', zone, ask)).toBe('2026-11-01T01:30:00-06:00');
    const standard = { ambiguousLocalTime: 'AssumeStandard', nonexistentLocalTime: 'Reject' } as const;
    expect(needsOccurrence(repeated, zone, standard)).toBe(false);
    expect(performedIso(repeated, '', zone, standard)).toBe('2026-11-01T01:30:00-06:00');
  });

  it('refuses a skipped time where the agency refuses it, naming the time it may mean', () => {
    expect(checkPerformed('2026-03-08T02:30', '', zone, ask, now)?.message).toMatch(
      /clocks went forward. Did you mean 2026-03-08 03:30/,
    );
  });

  it('counts agency dates across a month', () => {
    expect(addDays('2026-11-27', 7)).toBe('2026-12-04');
  });
});

describe('the future check in a repeated hour', () => {
  it('tests the occurrence that would be sent', () => {
    // 01:20 CDT on fall-back day: 01:10 happened once already (CDT) but its standard-time twin is still ahead.
    const now = Date.UTC(2026, 10, 1, 6, 20);
    expect(checkPerformed('2026-11-01T01:10', 'earlier', zone, ask, now)).toBeUndefined();
    expect(checkPerformed('2026-11-01T01:10', 'later', zone, ask, now)?.message).toBe('It cannot be in the future.');
  });
});
