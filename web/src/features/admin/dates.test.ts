// The agency's date, not the browser's or UTC's, and calendar dates read from their text.
import { formatDate, isCalendarDate, todayIn } from './dates';

describe('todayIn', () => {
  it("is the agency's date in its zone: still the day before in Chicago some hours after UTC midnight", () => {
    const justAfterUtcMidnight = Date.UTC(2026, 11, 10, 3, 0); // 2026-12-10 03:00 UTC
    expect(todayIn('America/Chicago', justAfterUtcMidnight)).toBe('2026-12-09');
    expect(todayIn('UTC', justAfterUtcMidnight)).toBe('2026-12-10');
  });
});

describe('isCalendarDate', () => {
  it('takes yyyy-MM-dd of a real day only', () => {
    expect(isCalendarDate('2026-12-09')).toBe(true);
    expect(isCalendarDate('2028-02-29')).toBe(true);
    expect(isCalendarDate('2026-02-29')).toBe(false);
    expect(isCalendarDate('2026-13-01')).toBe(false);
    expect(isCalendarDate('12/09/2026')).toBe(false);
    expect(isCalendarDate('')).toBe(false);
  });
});

describe('formatDate', () => {
  it('writes the date as it is, with no zone applied', () => {
    expect(formatDate('2026-01-01')).toBe('Jan 1, 2026');
    expect(formatDate('2026-12-31')).toBe('Dec 31, 2026');
    expect(formatDate(null)).toBe('');
  });
});
