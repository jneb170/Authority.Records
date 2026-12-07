// The builder's definition rules (ReportDefinitionValidator mirrored): uses from the server's flags, a new report, the
// output fitting its dimensions, the sort kept only while it names something of the report (officers never by a count),
// what is still missing, and the definition as it is sent.
import { describe, expect, it } from 'vitest';
import type { ReportSource } from './api';
import {
  canonicalValue,
  chargeIdsOf,
  definitionProblems,
  fieldsOutside,
  filterEditor,
  fitSort,
  newDefinition,
  normalize,
  sameDefinition,
  toRequest,
  typedValues,
  usesOf,
  withFilter,
  withOutput,
  withoutFilter,
  writtenLength,
} from './definition';

const source: ReportSource = {
  key: 'citations',
  label: 'Citations',
  grain: 'One row per issued citation',
  dateFields: [{ key: 'issue-date', label: 'Issue date', describes: 'the issue date' }],
  measures: ['citations'],
  fields: [
    {
      key: 'officer',
      label: 'Officer',
      uses: 'Dimension, Filter, Row',
      publicSafe: false,
      multiValued: false,
      byNameOnly: true,
      values: null,
      valuesAre: 'Officer keys',
    },
    {
      key: 'court',
      label: 'Court',
      uses: 'Dimension, Filter, Row',
      publicSafe: false,
      multiValued: false,
      byNameOnly: false,
      values: null,
      valuesAre: 'Court ids',
    },
    {
      key: 'hour',
      label: 'Hour',
      uses: 'Dimension, Filter',
      publicSafe: true,
      multiValued: false,
      byNameOnly: false,
      values: [{ key: '0', label: '00:00' }],
      valuesAre: null,
    },
    {
      key: 'zip',
      label: 'ZIP code',
      uses: 'Dimension, Filter, Row',
      publicSafe: false,
      multiValued: false,
      byNameOnly: false,
      values: null,
      valuesAre: 'ZIP codes',
    },
    {
      key: 'address',
      label: 'Address',
      uses: 'Row',
      publicSafe: false,
      multiValued: false,
      byNameOnly: false,
      values: null,
      valuesAre: null,
    },
    {
      key: 'code-group',
      label: 'Code group',
      uses: 'Dimension, Filter',
      publicSafe: false,
      multiValued: true,
      byNameOnly: false,
      values: null,
      valuesAre: 'Ids',
    },
  ],
};

describe('definition', () => {
  it('reads the uses the server writes as flags', () => {
    expect([...usesOf({ uses: 'Dimension, Filter, Row' })]).toEqual(['Dimension', 'Filter', 'Row']);
    expect([...usesOf({ uses: 'Row' })]).toEqual(['Row']);
  });

  it('starts a table of the first measure by the first dimension that is neither an officer nor a code group', () => {
    const d = newDefinition(source);
    expect(d).toMatchObject({
      source: 'citations',
      output: 'Table',
      rows: ['court'],
      measures: ['citations'],
      dateField: 'issue-date',
    });
    expect(definitionProblems(d, source)).toEqual([]);
  });

  it('fits the dimensions to the output', () => {
    const table = { ...newDefinition(source), rows: ['court', 'hour'], columns: null };
    const bar = withOutput(table, 'BarChart', source);
    expect(bar).toMatchObject({ rows: ['court'], columns: null });
    const line = withOutput(table, 'LineChart', source);
    expect(line).toMatchObject({ rows: ['court'], columns: 'period', grouping: 'Month' });
    const list = withOutput(table, 'Rows', source);
    expect(list).toMatchObject({ rows: [], columns: null, measures: [] });
    expect(list.rowFields).toEqual(['officer', 'court', 'zip']);
    // Back to a table, the measures come back.
    expect(withOutput(list, 'Table', source).measures).toEqual(['citations']);
  });

  it('keeps a sort only while it names a row dimension or a measure, and never ranks officers by a count', () => {
    const d = { ...newDefinition(source), sortBy: 'citations', sortDescending: true };
    expect(fitSort(d, source).sortBy).toBe('citations');
    const byOfficer = fitSort({ ...d, rows: ['officer'] }, source);
    expect(byOfficer.sortBy).toBeNull();
    expect(byOfficer.sortDescending).toBe(false);
    expect(fitSort({ ...d, rows: ['officer'], sortBy: 'officer' }, source).sortBy).toBe('officer');
    // A list sorts by its date or one of its columns.
    const list = withOutput(newDefinition(source), 'Rows', source);
    expect(fitSort({ ...list, sortBy: 'date' }, source).sortBy).toBe('date');
    expect(fitSort({ ...list, sortBy: 'hour' }, source).sortBy).toBeNull();
  });

  it('says what is still missing', () => {
    const d = newDefinition(source);
    expect(definitionProblems({ ...d, measures: [] }, source)).toEqual([
      { section: 'measures', message: 'Choose at least one measure.' },
    ]);
    expect(definitionProblems({ ...d, rows: ['court', 'hour'], columns: 'zip' }, source)[0]?.section).toBe(
      'dimensions',
    );
    expect(definitionProblems(withFilter(d, 'zip', []), source)[0]?.message).toMatch(/at least one value of zip code/);
    // A code group dimension needs its filter (D26).
    expect(definitionProblems({ ...d, rows: ['code-group'] }, source)[0]?.section).toBe('filters');
    expect(definitionProblems(withFilter({ ...d, rows: ['code-group'] }, 'code-group', ['g1']), source)).toEqual([]);
    const list = withOutput(d, 'Rows', source);
    expect(definitionProblems({ ...list, rowFields: [] }, source)[0]?.section).toBe('columns');
  });

  it("names the dimensions and filters the reader's catalog leaves out, but not a list's columns", () => {
    const d = { ...newDefinition(source), rows: ['officer-gone'], filters: [{ field: 'dps-code', values: ['1'] }] };
    expect(fieldsOutside(d, source)).toEqual(['officer-gone', 'dps-code']);
    const list = { ...withOutput(newDefinition(source), 'Rows', source), rowFields: ['zip', 'juvenile'] };
    expect(fieldsOutside(list, source)).toEqual([]);
  });

  it('sends a grouping only with period columns, and columns of its own only for a list', () => {
    const d = { ...newDefinition(source), grouping: 'Week' as const, rowFields: ['zip'] };
    expect(toRequest(d)).toMatchObject({ grouping: null, rowFields: [] });
    const line = withOutput(d, 'LineChart', source);
    expect(toRequest({ ...line, grouping: 'Week' })).toMatchObject({ columns: 'period', grouping: 'Week' });
    const list = withOutput(d, 'Rows', source);
    expect(toRequest(list)).toMatchObject({ rows: [], measures: [], rowFields: ['zip'] });
    // A direction without a sort is not sent.
    expect(toRequest({ ...newDefinition(source), sortDescending: true }).sortDescending).toBe(false);
  });

  it('reads a saved definition with every list present, and compares definitions as they are sent', () => {
    const saved = normalize({
      source: 'citations',
      output: 'Table',
      measures: ['citations'],
      rows: [],
      filters: [],
      rowFields: [],
    });
    expect(saved.columns).toBeNull();
    expect(sameDefinition(saved, { ...saved, grouping: 'Week' })).toBe(true);
    expect(sameDefinition(saved, { ...saved, rows: ['court'] })).toBe(false);
  });

  it('edits filters by field, and chooses each field its editor', () => {
    const d = withFilter(withFilter(newDefinition(source), 'zip', ['75074']), 'zip', ['75074', '75075']);
    expect(d.filters).toEqual([{ field: 'zip', values: ['75074', '75075'] }]);
    expect(withoutFilter(d, 'zip').filters).toEqual([]);
    expect(filterEditor({ key: 'hour', values: [{ key: '0', label: '00:00' }] })).toBe('values');
    expect(filterEditor({ key: 'owning-unit', values: null })).toBe('units');
    expect(filterEditor({ key: 'code-group', values: null })).toBe('codeGroups');
    expect(filterEditor({ key: 'charge', values: null })).toBe('charges');
    expect(filterEditor({ key: 'court', values: null })).toBe('courts');
    expect(filterEditor({ key: 'officer', values: null })).toBe('people');
    expect(filterEditor({ key: 'investigator', values: null })).toBe('people');
    expect(filterEditor({ key: 'zip', values: null })).toBe('text');
  });

  it('counts filter values as the audit row writes them, and says when they hold too many characters together', () => {
    expect(writtenLength('badge:4471')).toBe(10);
    expect(writtenLength("O'Fallon")).toBe(13);
    expect(writtenLength('Peñasco')).toBe(12);
    // An officer's name record key is 41 characters: 39 fit in the server's 1,600, 40 do not.
    const officers = Array.from({ length: 40 }, (_, i) => `name:${String(i).padStart(36, '0')}`);
    const tooMany = definitionProblems(withFilter(newDefinition(source), 'officer', officers), source);
    expect(tooMany).toContainEqual(
      expect.objectContaining({ section: 'filters', message: expect.stringContaining('too many long values') }),
    );
    const fits = definitionProblems(withFilter(newDefinition(source), 'officer', officers.slice(0, 39)), source);
    expect(fits.filter((p) => p.section === 'filters')).toEqual([]);
  });

  it("lists the charge ids a definition's charge filters hold, once each and without none", () => {
    let d = withFilter(newDefinition(source), 'charge', ['c2', 'none', 'c1', '00000000-0000-0000-0000-000000000000']);
    d = withFilter(withFilter(d, 'most-serious-charge', ['c1', 'c3']), 'zip', ['75074']);
    expect(chargeIdsOf(d)).toEqual(['c1', 'c2', 'c3']);
    expect(chargeIdsOf(undefined)).toEqual([]);
  });

  it('spells a charge, officer or investigator value as the server does, so a saved spelling still matches', () => {
    expect(canonicalValue('charge', 'AB-CD')).toBe('ab-cd');
    expect(canonicalValue('investigator', ' AB-CD ')).toBe('ab-cd');
    expect(canonicalValue('officer', 'name:AB-CD')).toBe('name:ab-cd');
    expect(canonicalValue('officer', 'badge: ab12|3 ')).toBe('badge:AB12/3');
    expect(canonicalValue('officer', 'none')).toBe('none');
    expect(canonicalValue('officer', 'badge:straße')).toBe('badge:STRAßE');
    expect(canonicalValue('officer', 'badge:ı1')).toBe('badge:ı1');
    expect(chargeIdsOf(withFilter(newDefinition(source), 'charge', ['C1', 'c1']))).toEqual(['c1']);
  });

  it('reads typed codes: split at commas, trimmed, once each, NIBRS and level codes in capitals', () => {
    expect(typedValues('offense-code', ' 13a, 220 ,13A,, ')).toEqual(['13A', '220']);
    expect(typedValues('city', "Plano, O'Fallon")).toEqual(['Plano', "O'Fallon"]);
    expect(typedValues('charge-level', 'f1, felony')).toEqual(['F1', 'FELONY']);
  });
});
