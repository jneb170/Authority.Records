// A report's URL: every value optional, a bad one falling back to its default, and the parameters a view sends.
import { describe, expect, it } from 'vitest';
import { cellLink, cellSearch, reportSearch, toCell, toParameters, withoutCell } from './reportSearch';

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
    expect(toParameters(s)).toEqual({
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
    expect(toParameters(s)).toMatchObject({ relative: 'YearToDate', comparison: 'None', from: null, to: null });
  });

  it('sends chosen dates only with both ends, in place of the relative period', () => {
    expect(toParameters(reportSearch.parse({ from: '2026-01-01', to: '2026-03-31', period: 'Last7Days' }))).toMatchObject(
      { from: '2026-01-01', to: '2026-03-31', relative: null },
    );
    expect(toParameters(reportSearch.parse({ from: '2026-01-01' }))).toMatchObject({
      from: null,
      to: null,
      relative: 'YearToDate',
    });
  });
});

describe('a drill-down', () => {
  it('names its cell, the total row and the total column when left out', () => {
    const link = cellLink({ period: 'Last7Days' }, { measure: 'offenses', row: 'Violent', column: null });
    const s = cellSearch.parse(link);
    expect(toCell(s)).toEqual({ measure: 'offenses', row: 'Violent', column: null, period: 'Current' });
    expect(toCell(cellSearch.parse({ cellMeasure: 'arrests' }))).toEqual({
      measure: 'arrests',
      row: null,
      column: null,
      period: 'Current',
    });
    expect(toCell(cellSearch.parse({}))).toBeUndefined();
  });

  it('keeps the run its figure came from', () => {
    const s = cellSearch.parse({ period: 'Last7Days', rows: 'code', cellMeasure: 'offenses', cellRow: '13A', page: 2 });
    expect(withoutCell(s)).toEqual({ period: 'Last7Days', rows: 'code' });
    expect(toParameters(withoutCell(s))).toMatchObject({ relative: 'Last7Days', rows: 'code' });
  });
});
