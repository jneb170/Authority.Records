// What the home page makes of the reports' answers: dates in the agency's zone, the comparison in words, the trend
// with its earlier year and the offense mix.
import {
  againstLastYear,
  agencyToday,
  hasEarlier,
  homeTiles,
  lastTwelveMonths,
  mixOf,
  offensesParameters,
  totalOf,
  trendOf,
  type AnalyticsSummary,
  type ReportResult,
} from './numbers';

describe('the period', () => {
  it('reads today in the agency’s zone, not the browser’s or UTC', () => {
    // 04:30 UTC on the 27th is still the 26th in Chicago.
    const now = new Date('2026-12-27T04:30:00Z');
    expect(agencyToday('America/Chicago', now)).toBe('2026-12-26');
    expect(agencyToday('Pacific/Auckland', now)).toBe('2026-12-27');
  });

  it('has no date without a zone, or with one the browser does not know', () => {
    expect(agencyToday(undefined)).toBeNull();
    expect(agencyToday('Nowhere/Never')).toBeNull();
  });

  it('runs twelve months, from the first of the month eleven back', () => {
    expect(lastTwelveMonths('2026-12-26')).toEqual({ from: '2026-01-01', to: '2026-12-26' });
    expect(lastTwelveMonths('2026-03-05')).toEqual({ from: '2025-04-01', to: '2026-03-05' });
    expect(lastTwelveMonths('2026-11-30')).toEqual({ from: '2025-12-01', to: '2026-11-30' });
  });

  it('asks for each offense by month with the same months a year earlier', () => {
    expect(offensesParameters('2026-01-01', '2026-12-26')).toMatchObject({
      from: '2026-01-01',
      to: '2026-12-26',
      grouping: 'Month',
      comparison: 'SamePeriodLastYear',
      rows: 'code',
      columns: 'period',
    });
  });
});

describe('against last year', () => {
  it('gives the percent only where the server gave one', () => {
    expect(againstLastYear(12, { value: 10, percentChange: 20 })).toEqual({
      text: 'Up 20.0% from 10 last year',
      direction: 'up',
    });
    expect(againstLastYear(19, { value: 20, percentChange: -5 })).toEqual({
      text: 'Down 5.0% from 20 last year',
      direction: 'down',
    });
    expect(againstLastYear(20, { value: 20, percentChange: 0 })).toEqual({
      text: 'Same as last year',
      direction: 'same',
    });
    // Under ten the server gives none: "up 200%" of one report says nothing.
    expect(againstLastYear(3, { value: 1, percentChange: null })).toEqual({ text: '1 last year', direction: null });
  });

  it('says nothing where there is no earlier figure', () => {
    expect(againstLastYear(3, null)).toBeNull();
    expect(againstLastYear(3, { value: null, percentChange: null })).toBeNull();
  });
});

const tile = (key: string, value: number | null, compared = true) =>
  ({
    key,
    title: `The server's title for ${key}`,
    value,
    unit: 'Incident',
    howCounted: '',
    priorPeriod: compared ? { value: 1, percentChange: null } : null,
    samePeriodLastYear: compared ? { value: 10, percentChange: 20 } : null,
    report: null,
  }) as unknown as AnalyticsSummary['tiles'][number];

describe('the tiles', () => {
  it('shows home’s six in home’s order, and leaves out one the reader’s answer lacks', () => {
    const summary = {
      tiles: [
        tile('cases-open', 8, false),
        tile('citations-needing-correction', 2),
        tile('arrests', 7),
        tile('incidents-entered', 12),
      ],
    } as unknown as AnalyticsSummary;
    expect(homeTiles(summary).map((t) => [t.key, t.title, t.figure, t.now])).toEqual([
      ['incidents-entered', 'Incidents entered', '12', false],
      ['arrests', 'Arrests', '7', false],
      ['cases-open', 'Open cases', '8', true],
    ]);
  });

  it('writes a count there is none of as n/a, never zero', () => {
    const [shown] = homeTiles({ tiles: [tile('arrests', null)] } as unknown as AnalyticsSummary);
    expect(shown?.figure).toBe('n/a');
  });
});

const months = ['202609', '202610', '202611', '202612'];
const labels = ['September 2026', 'October 2026', 'November 2026', 'December 2026'];
const cells = (values: number[], before: (number | null)[]) => [
  ...months.map((column, i) => ({
    measure: 'offenses',
    column,
    value: values[i] ?? 0,
    samePeriodLastYear: before[i] === null ? null : { value: before[i], percentChange: null },
  })),
  {
    measure: 'offenses',
    column: 'total',
    value: values.reduce((a, b) => a + b, 0),
    samePeriodLastYear: { value: 30, percentChange: -10 },
  },
];
const result = (rows: [string, number[]][], before: (number | null)[] = [0, 0, 2, 5]) =>
  ({
    columns: [...months.map((key, i) => ({ key, label: labels[i] })), { key: 'total', label: 'Total' }],
    rows: rows.map(([label, values]) => ({ key: label, label, cells: cells(values, before) })),
    total: {
      cells: cells(
        months.map((_, i) => rows.reduce((sum, [, values]) => sum + (values[i] ?? 0), 0)),
        before,
      ),
    },
  }) as unknown as ReportResult;

describe('the trend', () => {
  it('has a point a month with last year’s, and starts the earlier year at its first month that counted', () => {
    const trend = trendOf(result([['23C Shoplifting', [3, 4, 2, 6]]]), '2026-12-31');
    expect(trend.map((p) => [p.label, p.value, p.earlier.value])).toEqual([
      ['Sep 2026', 3, null],
      ['Oct 2026', 4, null],
      ['Nov 2026', 2, 2],
      ['Dec 2026', 6, 5],
    ]);
    expect(trend[0]?.earlier.text).toBe('n/a');
  });

  it('keeps a zero inside the earlier year: a month without crime is not a month without records', () => {
    const trend = trendOf(result([['23C Shoplifting', [3, 4, 2, 6]]], [4, 0, 2, 5]), '2026-12-31');
    expect(trend.map((p) => p.earlier.value)).toEqual([4, 0, 2, 5]);
  });

  it('says the last month is so far until its last day', () => {
    const last = (to: string) => trendOf(result([['23C Shoplifting', [3, 4, 2, 6]]]), to).map((p) => p.label);
    expect(last('2026-12-30')).toEqual(['Sep 2026', 'Oct 2026', 'Nov 2026', 'Dec 2026 so far']);
    expect(last('2026-12-31')[3]).toBe('Dec 2026');
    // The day before a leap day is not the end of February.
    expect(last('2028-02-28')[3]).toBe('Dec 2026 so far');
    expect(last('2028-02-29')[3]).toBe('Dec 2026');
  });

  it('sets the year against the one before only with half of it or more', () => {
    const point = (earlier: number | null) => ({
      key: 'k',
      label: 'l',
      value: 1,
      text: '1',
      earlier: { value: earlier, text: '' },
    });
    expect(hasEarlier([...Array<number | null>(6).fill(null), ...Array<number>(6).fill(2)].map(point))).toBe(true);
    expect(hasEarlier([...Array<number | null>(7).fill(null), ...Array<number>(5).fill(2)].map(point))).toBe(false);
  });

  it('gives the period’s total with last year’s', () => {
    expect(totalOf(result([['23C Shoplifting', [3, 4, 2, 6]]]))).toEqual({
      figure: '15',
      against: { text: 'Down 10.0% from 30 last year', direction: 'down' },
    });
  });
});

describe('the offense mix', () => {
  const offense = (label: string, total: number): [string, number[]] => [label, [total, 0, 0, 0]];

  it('lists the most reported first and gathers the rest, so the bars add up to the total', () => {
    const mix = mixOf(
      result([
        offense('13B Simple Assault', 10),
        offense('23C Shoplifting', 17),
        offense('220 Burglary', 9),
        offense('290 Vandalism', 0),
        offense('23H All Other Larceny', 7),
        offense('240 Motor Vehicle Theft', 3),
      ]),
      3,
    );
    expect(mix.map((m) => [m.label, m.value])).toEqual([
      ['23C Shoplifting', 17],
      ['13B Simple Assault', 10],
      ['220 Burglary', 9],
      ['All other offenses (2)', 10],
    ]);
    expect(mix.reduce((sum, m) => sum + m.value, 0)).toBe(46);
  });

  it('has no "other" bar when every offense has its own, and no bar at all when nothing was reported', () => {
    expect(mixOf(result([offense('23C Shoplifting', 2)])).map((m) => m.label)).toEqual(['23C Shoplifting']);
    expect(mixOf(result([offense('23C Shoplifting', 0)]))).toEqual([]);
  });
});
