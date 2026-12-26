// A report's URL: every value optional, a bad one falling back to its default, and the parameters a view sends.
import { describe, expect, it } from 'vitest';
import {
  cellLink,
  cellSearch,
  reportSearch,
  toCell,
  toCellParameters,
  toParameters,
  withoutCell,
} from './reportSearch';

describe('reportSearch', () => {
  it('reads every filter and choice', () => {
    const s = reportSearch.parse({
      period: 'Last28Days',
      compare: 'Both',
      rows: 'code',
      columns: 'zip',
      measure: 'victims',
      split: 'attempted-completed',
      basis: 'Entered',
      grouping: 'Week',
      areas: ['75074', 'Plano'],
      units: ['11111111-1111-1111-1111-111111111111'],
      codes: ['13A'],
    });
    expect(toParameters(s, 'clearance')).toEqual({
      from: null,
      to: null,
      relative: 'Last28Days',
      comparison: 'Both',
      rows: 'code',
      columns: 'zip',
      measure: 'victims',
      split: 'attempted-completed',
      dateBasis: 'Entered',
      grouping: 'Week',
      areaLayerId: null,
      areas: ['75074', 'Plano'],
      owningUnitIds: ['11111111-1111-1111-1111-111111111111'],
      codes: ['13A'],
    });
  });

  it('falls back to the defaults for bad values, and runs the year to date with no comparison', () => {
    const s = reportSearch.parse({
      period: 'Forever',
      compare: 'Everything',
      basis: 'Whenever',
      grouping: 'Fortnight',
      from: '1 Jan',
      units: ['not-a-guid'],
    });
    expect(s).toEqual({});
    expect(toParameters(s, 'clearance')).toMatchObject({
      relative: 'YearToDate',
      comparison: 'None',
      from: null,
      to: null,
    });
  });

  it('sends chosen dates only with both ends, in place of the relative period', () => {
    expect(
      toParameters(reportSearch.parse({ from: '2026-01-01', to: '2026-03-31', period: 'Last7Days' }), 'clearance'),
    ).toMatchObject({ from: '2026-01-01', to: '2026-03-31', relative: null });
    expect(toParameters(reportSearch.parse({ from: '2026-01-01' }), 'clearance')).toMatchObject({
      from: null,
      to: null,
      relative: 'YearToDate',
    });
  });
});

describe('a drill-down', () => {
  it('names its cell, the total row and the total column when left out', () => {
    const link = cellLink(
      { period: 'Last7Days' },
      { measure: 'offenses', row: 'Violent', column: null },
      { from: '2026-11-25', to: '2026-12-01' },
    );
    const s = cellSearch.parse(link);
    expect(toCell(s)).toEqual({ measure: 'offenses', row: 'Violent', column: null, period: 'Current', part: null });
    expect(toCell(cellSearch.parse({ cellMeasure: 'arrests' }))).toEqual({
      measure: 'arrests',
      row: null,
      column: null,
      period: 'Current',
      part: null,
    });
    expect(toCell(cellSearch.parse({}))).toBeUndefined();
  });

  it('keeps the run its figure came from', () => {
    const s = cellSearch.parse({ period: 'Last7Days', rows: 'code', cellMeasure: 'offenses', cellRow: '13A', page: 2 });
    expect(withoutCell(s)).toEqual({ period: 'Last7Days', rows: 'code' });
    expect(toParameters(withoutCell(s), 'clearance')).toMatchObject({ relative: 'Last7Days', rows: 'code' });
  });
});

describe('a drill-down of a figure', () => {
  it("lists the rows of the run's own dates, so a figure clicked after midnight is still the one listed (D19)", () => {
    const link = cellLink(
      { period: 'Last7Days', rows: 'code' },
      { measure: 'offenses', row: '13A', column: 'total' },
      { from: '2026-11-25', to: '2026-12-01' },
    );
    expect(toCellParameters(cellSearch.parse(link), 'clearance')).toMatchObject({
      from: '2026-11-25',
      to: '2026-12-01',
      relative: null,
      rows: 'code',
    });
    // The way back keeps the period as chosen.
    expect(withoutCell(cellSearch.parse(link))).toEqual({ period: 'Last7Days', rows: 'code' });
  });

  it('names a comparison period and a part of a rate', () => {
    const link = cellLink(
      {},
      { measure: 'clearances.rate', row: null, column: null, period: 'PriorPeriod', part: 'Denominator' },
      { from: '2026-01-01', to: '2026-12-01' },
    );
    expect(toCell(cellSearch.parse(link))).toEqual({
      measure: 'clearances.rate',
      row: null,
      column: null,
      period: 'PriorPeriod',
      part: 'Denominator',
    });
    expect(
      cellLink(
        {},
        { measure: 'offenses', row: null, column: null, period: 'Current' },
        { from: '2026-01-01', to: '2026-12-01' },
      ).cellPeriod,
    ).toBeUndefined();
  });

  it('compares offenses with last year by default (D18), and nothing else', () => {
    expect(toParameters({}, 'offenses-by-period-and-area').comparison).toBe('SamePeriodLastYear');
    expect(toParameters({ compare: 'None' }, 'offenses-by-period-and-area').comparison).toBe('None');
    expect(toParameters({}, 'arrests-by-charge').comparison).toBe('None');
  });

  it('sends a layer with codes of it and keeps it in a figure’s link; without codes too, so that the server refuses it and the whole agency is not counted (1.12, D24)', () => {
    const layer = '0f8fad5b-d9cb-469f-a165-70867728950e';
    const search = reportSearch.parse({ layer, areas: ['11'] });
    expect(toParameters(search, 'clearance')).toMatchObject({ areaLayerId: layer, areas: ['11'] });
    expect(toParameters({ layer }, 'clearance')).toMatchObject({ areaLayerId: layer, areas: [] });
    const tooMany = reportSearch.parse({ layer, areas: Array.from({ length: 31 }, (_, i) => String(i)) });
    expect(toParameters(tooMany, 'clearance')).toMatchObject({ areaLayerId: layer, areas: [] });
    const link = cellLink(
      search,
      { measure: 'offenses', row: null, column: null },
      { from: '2026-01-01', to: '2026-12-01' },
    );
    expect(toCellParameters(cellSearch.parse(link), 'clearance')).toMatchObject({ areaLayerId: layer, areas: ['11'] });
    expect(reportSearch.parse({ layer: 'Patrol beats' }).layer).toBeUndefined();
  });
});
