// How figures read: whole counts, a rate as a percentage of its fraction, days for medians, and "n/a", never 0.
import { describe, expect, it } from 'vitest';
import { drillsDown, formatChange, formatComparison, formatFigure, formatPeriod } from './format';

describe('formatFigure', () => {
  it('reads each kind', () => {
    expect(formatFigure(1234, 'Count')).toBe('1,234');
    expect(formatFigure(0.25, 'Rate')).toBe('25.0%');
    expect(formatFigure(1.5, 'Rate')).toBe('150.0%');
    expect(formatFigure(4.5, 'Median')).toBe('4.5 days');
    expect(formatFigure(1, 'Percentile90')).toBe('1 day');
  });

  it('shows a figure there is none of as n/a, never 0', () => {
    expect(formatFigure(null, 'Rate')).toBe('n/a');
    expect(formatFigure(undefined, 'Count')).toBe('n/a');
    expect(formatFigure(0, 'Count')).toBe('0');
  });
});

describe('comparisons', () => {
  it('give the percent change only where the server gives one', () => {
    expect(formatComparison('Prior', { value: 12, percentChange: 20 }, 'Count')).toBe('Prior: 12 (+20.0%)');
    expect(formatComparison('Last year', { value: 3, percentChange: null }, 'Count')).toBe('Last year: 3');
    expect(formatChange(-5)).toBe('−5.0%');
    expect(formatChange(0)).toBe('0.0%');
  });
});

it('lists the records of a count above 0 and of a median, and of a rate only through its counts', () => {
  expect(drillsDown('Count', 3)).toBe(true);
  expect(drillsDown('DistinctCount', 1)).toBe(true);
  expect(drillsDown('Count', 0)).toBe(false);
  expect(drillsDown('Median', 4.5)).toBe(true);
  expect(drillsDown('Percentile90', 0)).toBe(true);
  expect(drillsDown('Median', null)).toBe(false);
  expect(drillsDown('Rate', 0.25)).toBe(false);
});

it('reads a period', () => {
  expect(formatPeriod('2026-01-01', '2026-12-01')).toBe('Jan 1, 2026 to Dec 1, 2026');
  expect(formatPeriod('2026-11-30', '2026-11-30')).toBe('Nov 30, 2026');
});
