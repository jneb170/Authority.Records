// A tile's figure, comparisons and unit, and the report link built as the reports route reads it.
import { expect, it } from 'vitest';
import type { AnalyticsTile } from './api';
import { comparison, figure, reportSearchOf, unitText } from './tiles';

const tile = (over: Partial<AnalyticsTile>): AnalyticsTile => ({
  key: 'arrests',
  title: 'Arrests',
  measure: 'arrests',
  unit: 'Arrest',
  value: 3,
  priorPeriod: null,
  samePeriodLastYear: null,
  howCounted: 'Counts arrests.',
  report: null,
  ...over,
});

it('reads a figure, n/a for none, never 0', () => {
  expect(figure(1234)).toBe('1,234');
  expect(figure(null)).toBe('n/a');
  expect(comparison('Prior period', { value: 12, percentChange: -25 })).toBe('Prior period: 12 (−25.0%)');
});

it('names the unit in the plural where the figure is not one', () => {
  expect(unitText(tile({ value: 3 }))).toBe('arrests');
  expect(unitText(tile({ value: 1 }))).toBe('arrest');
  expect(unitText(tile({ unit: 'Case', value: 0 }))).toBe('cases');
});

it("puts only the server's parameters that differ from the report's defaults in the URL", () => {
  expect(
    reportSearchOf({
      from: null,
      to: null,
      relative: 'Last7Days',
      grouping: null,
      comparison: 'Both',
      dateBasis: null,
      areas: [],
      owningUnitIds: [],
      codes: [],
      rows: 'category',
      columns: 'none',
      measure: 'offenses',
      split: null,
    }),
  ).toEqual({
    period: 'Last7Days',
    from: undefined,
    to: undefined,
    compare: 'Both',
    rows: 'category',
    columns: 'none',
    measure: 'offenses',
    split: undefined,
    basis: undefined,
    grouping: undefined,
    areas: undefined,
    units: undefined,
    codes: undefined,
  });
});
