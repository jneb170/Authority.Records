// How a report's answer becomes a chart on the analytics page: the areas with those the report left out, the bars, the
// shares cleared with both of their counts, and the open cases by age.
import { describe, expect, it } from 'vitest';
import {
  areaBars,
  areaHeading,
  areaCountsOf,
  areaParameters,
  caseAges,
  clearanceBars,
  firstLayer,
  layerRows,
  topRows,
  type ReportResult,
} from './charts';

type Row = NonNullable<ReportResult['rows']>[number];
type Cell = Row['cells'][number];
const cell = (measure: string, value: number | null, column: string | null = null, lastYear?: number): Cell => ({
  measure,
  column,
  value,
  suppressed: false,
  priorPeriod: null,
  samePeriodLastYear: lastYear === undefined ? null : { value: lastYear, percentChange: null },
});
const result = (rows: Row[], total: Cell[] = [], columns: { key: string; label: string }[] = []) =>
  ({
    rows,
    columns,
    total: { key: 'total', label: 'Total', cells: total },
    measures: [],
    metadata: {},
  }) as unknown as ReportResult;

describe('the layer a count by area asks for', () => {
  it('names a layer as the reports do, and asks the period with last year', () => {
    expect(layerRows('52247234-6EEE-46a1-b744-75ac0282c5fe')).toBe('layer:522472346eee46a1b74475ac0282c5fe');
    expect(areaParameters('Last28Days', '52247234-6eee-46a1-b744-75ac0282c5fe')).toMatchObject({
      relative: 'Last28Days',
      comparison: 'SamePeriodLastYear',
      rows: 'layer:522472346eee46a1b74475ac0282c5fe',
      columns: 'none',
    });
  });

  it('takes the beats first, else the first layer', () => {
    expect(firstLayer([{ kind: 'District' }, { kind: 'Beat' }])).toEqual({ kind: 'Beat' });
    expect(firstLayer([{ kind: 'District' }, { kind: 'Other' }])).toEqual({ kind: 'District' });
    expect(firstLayer([])).toBeUndefined();
  });
});

describe('the counts by area', () => {
  const run = result(
    [
      { key: '12', label: '12 (Park Blvd east)', cells: [cell('offenses', 2, null, 7)] },
      { key: '21', label: '21 (Downtown west)', cells: [cell('offenses', 4, null, 0)] },
      { key: 'none', label: 'No location', cells: [cell('offenses', 3, null, 0)] },
    ],
    [cell('offenses', 9)],
  );
  const listed = [
    { code: '11', name: 'Park Blvd west' },
    { code: '12', name: 'Park Blvd east' },
    { code: '21', name: 'Downtown west' },
  ];

  it('gives an area the report left out its row of none, and keeps the records with no area apart', () => {
    const counts = areaCountsOf(run, listed);
    expect(counts.areas.map((a) => [a.code, a.value, a.earlier])).toEqual([
      ['12', 2, 7],
      ['21', 4, 0],
      ['11', 0, 0],
    ]);
    expect(counts.areas[2]?.label).toBe('11 (Park Blvd west)');
    expect(counts).toMatchObject({
      elsewhere: [{ label: 'No location', value: 3 }],
      total: 9,
      most: 4,
      unplaced: false,
    });
  });

  it('draws the bars the most first, last year beside each, and those with no area last', () => {
    expect(areaBars(areaCountsOf(run, listed)).map((b) => [b.label, b.text, b.note])).toEqual([
      ['21 (Downtown west)', '4', '0 last year'],
      ['12 (Park Blvd east)', '2', '7 last year'],
      ['11 (Park Blvd west)', '0', '0 last year'],
      ['No location', '3', '0 last year'],
    ]);
  });

  it('takes no row of records outside the areas for an area, however many it holds', () => {
    const rows = [
      ['12', '12 (Park Blvd east)', 5],
      ['outside', 'Outside the areas', 40],
      ['no-coordinates', 'No coordinates', 7],
      ['unreadable', 'Location not readable', 2],
      ['none', 'No location', 0],
    ] as const;
    const counts = areaCountsOf(
      result(
        rows.map(([key, label, n]) => ({ key, label, cells: [cell('offenses', n)] })),
        [cell('offenses', 54)],
      ),
      listed,
    );
    expect(counts.areas.map((a) => [a.code, a.value])).toEqual([
      ['12', 5],
      ['11', 0],
      ['21', 0],
    ]);
    expect(counts.most).toBe(5);
    expect(areaBars(counts).map((b) => [b.label, b.text])).toEqual([
      ['12 (Park Blvd east)', '5'],
      ['11 (Park Blvd west)', '0'],
      ['21 (Downtown west)', '0'],
      ['Outside the areas', '40'],
      ['No coordinates', '7'],
      ['Location not readable', '2'],
    ]);
  });

  it('says of no area that it counted nothing while records wait to be placed', () => {
    const waiting = (n: number | null) =>
      areaCountsOf(
        result([{ key: 'not-placed', label: 'Area not worked out yet', cells: [cell('offenses', n)] }]),
        listed,
      );
    expect(waiting(9)).toMatchObject({ areas: [], unplaced: true });
    expect(waiting(null)).toMatchObject({ areas: [], unplaced: true });
    // None waiting now (only in last year's period): every area is accounted for.
    expect(waiting(0).areas).toHaveLength(3);
  });

  it('writes no last year while records of last year wait to be placed', () => {
    const run = (placed: boolean) =>
      areaCountsOf(
        result([
          { key: '12', label: '12', cells: [cell('offenses', 2, null, 7)] },
          { key: placed ? 'outside' : 'not-placed', label: 'Not in one', cells: [cell('offenses', 0, null, 3)] },
        ]),
        listed,
      );
    expect(areaBars(run(false)).map((b) => [b.text, b.note])).toEqual([
      ['2', undefined],
      ['0', undefined],
      ['0', undefined],
    ]);
    // Placed, but outside every area: last year's keeps its row though this year has none.
    expect(areaBars(run(true)).at(-1)).toMatchObject({ label: 'Not in one', text: '0', note: '3 last year' });
  });

  it('gives a layer of more areas than are drawn its first bars, and the rest one', () => {
    const tracts = (n: number) => Array.from({ length: n }, (_, i) => ({ code: `T${i}`, name: `T${i}` }));
    const counted = result(
      tracts(30).map((t) => ({ key: t.code, label: t.name, cells: [cell('offenses', 2)] })),
      [cell('offenses', 60)],
    );
    const bars = areaBars(areaCountsOf(counted, tracts(300)));
    expect(bars).toHaveLength(25);
    expect(bars.at(-1)).toMatchObject({ label: 'All other areas (276)', text: '12' });
    expect(areaBars(areaCountsOf(counted, tracts(60)))).toHaveLength(60);
  });

  it('matches an area by its code in capitals, as the reports key it', () => {
    const counts = areaCountsOf(result([{ key: 'N1', label: 'n1 (North)', cells: [cell('offenses', 5)] }]), [
      { code: 'n1', name: 'North' },
      { code: 'n2', name: 'Beat N2' },
    ]);
    expect(counts.areas.map((a) => [a.code, a.label, a.value])).toEqual([
      ['N1', 'n1 (North)', 5],
      ['N2', 'Beat N2', 0],
    ]);
  });

  it('heads an area as the reports do', () => {
    expect(areaHeading('11', 'Beat 11')).toBe('Beat 11');
    expect(areaHeading('11', '11')).toBe('11');
    expect(areaHeading('1', 'Beat 11')).toBe('1 (Beat 11)');
  });

  it('writes no last year where there is none, and never draws a withheld figure as none', () => {
    const first = result([
      { key: '12', label: '12', cells: [cell('offenses', 2, null, 0)] },
      { key: '21', label: '21', cells: [cell('offenses', null)] },
    ]);
    const counts = areaCountsOf(first, [{ code: '21', name: '21' }]);
    expect(counts.areas.map((a) => a.code)).toEqual(['12']);
    expect(areaBars(counts).map((b) => [b.text, b.note])).toEqual([['2', undefined]]);
  });
});

describe('the bars of a table', () => {
  it('keeps the first rows and adds the rest together, so the bars sum to the total', () => {
    const run = result(
      ['a', 'b', 'c', 'd'].map((key, i) => ({
        key,
        label: `Charge ${key}`,
        cells: [cell('arrests', 1, '202612'), cell('arrests', i === 3 ? 0 : 4 - i, 'total')],
      })),
    );
    expect(topRows(run, 2, 'All other charges').map((b) => [b.label, b.text])).toEqual([
      ['Charge a', '4'],
      ['Charge b', '3'],
      ['All other charges (1)', '2'],
    ]);
  });

  it('reads the open cases by age from the total row, and draws nothing when none is open', () => {
    const bands = [
      { key: '0-30', label: '0 to 30 days' },
      { key: '181+', label: 'Over 180 days' },
      { key: 'total', label: 'Total' },
    ];
    const open = result(
      [],
      [cell('cases.open', 8, '0-30'), cell('cases.open', 0, '181+'), cell('cases.open', 8, 'total')],
      bands,
    );
    expect(caseAges(open).map((b) => [b.label, b.text])).toEqual([
      ['0 to 30 days', '8'],
      ['Over 180 days', '0'],
    ]);
    const none = result([], [cell('cases.open', 0, '0-30'), cell('cases.open', 0, '181+')], bands);
    expect(caseAges(none)).toEqual([]);
  });
});

describe('the share of offenses cleared', () => {
  const row = (key: string, of: number, cleared: number | null, share: number | null) => ({
    key,
    label: key,
    cells: [cell('offenses', of), cell('clearances.cohort', cleared), cell('clearances.cohort-rate', share)],
  });

  it('gives each share with both of its counts, and no bar to a category with no offense', () => {
    const bars = clearanceBars(
      result([row('Violent', 5, 2, 0.4), row('Property', 0, 0, null), row('Other', 36, 18, 0.5)]),
    );
    expect(bars.map((b) => [b.label, b.value, b.text, b.note])).toEqual([
      ['Violent', 40, '40.0%', '2 of 5 cleared'],
      ['Other', 50, '50.0%', '18 of 36 cleared'],
    ]);
  });

  it('reads a withheld share as n/a, and draws nothing when every share is withheld', () => {
    expect(clearanceBars(result([row('Violent', 5, 2, 0.4), row('Other', 3, null, null)])).map((b) => b.text)).toEqual([
      '40.0%',
      'n/a',
    ]);
    expect(clearanceBars(result([row('Violent', 5, null, null)]))).toEqual([]);
  });
});
