// The periods a public table may be prepared for: only whole months, quarters and years that have ended, most recent
// first, across a year's turn, and how each reads.
import { describe, expect, it } from 'vitest';
import { dayBefore, endedPeriods, periodLabel, todayIn } from './periods';

describe('endedPeriods', () => {
  it('offers the months before the current one, across the turn of the year', () => {
    expect(endedPeriods('Month', '2026-02-10', 3)).toEqual([
      { start: '2026-01-01', label: 'January 2026' },
      { start: '2025-12-01', label: 'December 2025' },
      { start: '2025-11-01', label: 'November 2025' },
    ]);
  });

  it('offers the quarters before the current one', () => {
    expect(endedPeriods('Quarter', '2026-04-01', 2)).toEqual([
      { start: '2026-01-01', label: 'Q1 2026 (Jan to Mar)' },
      { start: '2025-10-01', label: 'Q4 2025 (Oct to Dec)' },
    ]);
    expect(endedPeriods('Quarter', '2026-03-31', 1)).toEqual([{ start: '2025-10-01', label: 'Q4 2025 (Oct to Dec)' }]);
  });

  it('offers the years before the current one', () => {
    expect(endedPeriods('Year', '2026-12-31', 2)).toEqual([
      { start: '2025-01-01', label: '2025' },
      { start: '2024-01-01', label: '2024' },
    ]);
  });
});

describe('periodLabel', () => {
  it('reads a period from its kind and first day', () => {
    expect(periodLabel('Month', '2026-11-01')).toBe('November 2026');
    expect(periodLabel('Quarter', '2026-07-01')).toBe('Q3 2026 (Jul to Sep)');
    expect(periodLabel('Year', '2025-01-01')).toBe('2025');
  });
});

describe('days', () => {
  it('gives the agency-local day and the day before it', () => {
    // 03:30 UTC on 1 December is still 30 November in Chicago.
    expect(todayIn('America/Chicago', Date.UTC(2026, 11, 1, 3, 30))).toBe('2026-11-30');
    expect(dayBefore('2026-03-01')).toBe('2026-02-28');
    expect(dayBefore('2026-01-01')).toBe('2025-12-31');
  });
});
