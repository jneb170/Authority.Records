// A custom report's definition as the builder edits it (roadmap 1.28; spec D22 to D24; Review "PR 7", items 1 and 3):
// one source, up to two row dimensions, columns that are the period, another dimension or none, one to six of the
// source's measures, the date that places a record in the period, "is one of" filters, the sort and the output. Every
// key comes from the reader's field catalog (GET /reports/catalog's sources), so the screen offers only what the server
// would take from this reader. The server's ReportDefinitionValidator stays the authority: these rules only keep the
// form from building what it would refuse, and each names the rule it mirrors.
import type { ReportPeriodGrouping } from '../api';
import type { ReportDefinition, ReportField, ReportFilter, ReportOutput, ReportSource } from './api';

/** SavedReports (Modules.Records.Domain/Common/SavedReports.cs): the limits of a definition. */
export const limits = {
  nameMaxLength: 100,
  descriptionMaxLength: 500,
  maxDimensions: 2,
  maxMeasures: 6,
  maxFilters: 12,
  maxFilterValues: 50,
  filterValueMaxLength: 60,
  /** SavedReports.MaxFilterCharacters: the filter values together, counted as the audit row writes them. */
  maxFilterCharacters: 1600,
  maxRowFields: 12,
  maxSharedUnits: 20,
} as const;

/** SavedReports.PeriodDimension: the columns are the period. */
export const periodColumns = 'period';
/** BuilderRows.DateSort: a list of records sorted by its date. */
export const dateSort = 'date';
/** ReportFieldCatalog.CodeGroup. */
export const codeGroupField = 'code-group';

/** A definition with every list present, as the screen holds it. */
export type Definition = Required<Omit<ReportDefinition, 'grouping' | 'columns' | 'dateField' | 'sortBy'>> & {
  grouping: ReportPeriodGrouping | null;
  columns: string | null;
  dateField: string | null;
  sortBy: string | null;
};

export type FieldUse = 'Dimension' | 'Filter' | 'Row';

/** The uses of a field: the server writes its flags as "Dimension, Filter, Row" (ReportFieldUses). */
export function usesOf(field: Pick<ReportField, 'uses'>): Set<FieldUse> {
  return new Set(
    field.uses
      .split(',')
      .map((u) => u.trim())
      .filter((u): u is FieldUse => u === 'Dimension' || u === 'Filter' || u === 'Row'),
  );
}

export const canUse = (field: Pick<ReportField, 'uses'> | undefined, use: FieldUse) =>
  !!field && usesOf(field).has(use);

export const fieldOf = (source: ReportSource | undefined, key: string | null | undefined) =>
  key ? source?.fields.find((f) => f.key === key) : undefined;

/** A definition as the screen holds it, from one the server sent (a saved report's) or a partial one. */
export function normalize(d: ReportDefinition): Definition {
  return {
    source: d.source ?? '',
    output: d.output ?? 'Table',
    rows: [...(d.rows ?? [])],
    columns: d.columns ?? null,
    grouping: d.columns === periodColumns ? (d.grouping ?? 'Month') : null,
    measures: [...(d.measures ?? [])],
    dateField: d.dateField ?? null,
    filters: (d.filters ?? []).map((f) => ({ field: f.field, values: [...f.values] })),
    sortBy: d.sortBy ?? null,
    sortDescending: d.sortDescending ?? false,
    rowFields: [...(d.rowFields ?? [])],
  };
}

/** A new report over a source: a table of its first measure by its first dimension, dated by its first date. */
export function newDefinition(source: ReportSource): Definition {
  const first = source.fields.find((f) => canUse(f, 'Dimension') && !f.byNameOnly && f.key !== codeGroupField);
  return {
    source: source.key,
    output: 'Table',
    rows: first ? [first.key] : [],
    columns: null,
    grouping: null,
    measures: source.measures.slice(0, 1),
    dateField: source.dateFields[0]?.key ?? null,
    filters: [],
    sortBy: null,
    sortDescending: false,
    rowFields: [],
  };
}

/**
 * The definition with another output, its dimensions fitted to it (ReportDefinitionValidator, "The output fits the
 * dimensions"): a bar chart has one row dimension and no columns; a line chart has period columns and at most one row
 * dimension; a list of records has no dimensions and no measures, but columns of its own.
 */
export function withOutput(d: Definition, output: ReportOutput, source: ReportSource): Definition {
  const firstDimension = source.fields.find(
    (f) => canUse(f, 'Dimension') && !f.byNameOnly && f.key !== codeGroupField,
  )?.key;
  const measures = d.measures.length > 0 ? d.measures : source.measures.slice(0, 1);
  const next: Definition = { ...d, output };
  switch (output) {
    case 'Rows':
      return {
        ...next,
        rows: [],
        columns: null,
        grouping: null,
        measures: [],
        sortBy: null,
        sortDescending: false,
        rowFields:
          d.rowFields.length > 0
            ? d.rowFields
            : source.fields
                .filter((f) => canUse(f, 'Row'))
                .slice(0, 3)
                .map((f) => f.key),
      };
    case 'BarChart': {
      const row = d.rows[0] ?? (d.columns && d.columns !== periodColumns ? d.columns : firstDimension);
      return fitSort(
        { ...next, rows: row ? [row] : [], columns: null, grouping: null, measures, rowFields: [] },
        source,
      );
    }
    case 'LineChart':
      return fitSort(
        {
          ...next,
          rows: d.rows.slice(0, 1),
          columns: periodColumns,
          grouping: d.grouping ?? 'Month',
          measures,
          rowFields: [],
        },
        source,
      );
    default:
      return fitSort({ ...next, measures, rowFields: [] }, source);
  }
}

/** The sort, kept only while it names a row dimension or a measure of the report (a list: its date or a column). */
export function fitSort(d: Definition, source?: ReportSource): Definition {
  if (!d.sortBy) return d;
  const keeps =
    d.output === 'Rows'
      ? d.sortBy === dateSort || d.rowFields.includes(d.sortBy)
      : sortChoices(d, source).has(d.sortBy);
  return keeps ? d : { ...d, sortBy: null, sortDescending: false };
}

/**
 * What a table or chart may be sorted by: its row dimensions, and its measures unless a dimension is an officer or an
 * investigator, who are listed by name only and never ranked by a count (D16, D24).
 */
export function sortChoices(d: Definition, source?: ReportSource): Set<string> {
  const byNameOnly = [...d.rows, d.columns].some((k) => fieldOf(source, k)?.byNameOnly);
  return new Set([...d.rows, ...(byNameOnly ? [] : d.measures)]);
}

/**
 * The keys of a definition that the reader's catalog does not offer for their use (a dimension or filter that needs a
 * permission the reader lacks, or a Texas field outside Texas): the catalog leaves such a field out (D23), the server
 * refuses a save of it, and so the definition is not edited or copied here; a saved report by its id still runs, or is
 * refused naming what it needs. A list's column is not one: the server leaves a column the reader may not read out of
 * the list and names it (D11), on a run and on a save alike, so the form keeps it as it is.
 */
export function fieldsOutside(d: Definition, source: ReportSource): string[] {
  const outside = (key: string, use: FieldUse) => !canUse(fieldOf(source, key), use);
  const keys = [
    ...d.rows.filter((k) => outside(k, 'Dimension')),
    ...(d.columns && d.columns !== periodColumns && outside(d.columns, 'Dimension') ? [d.columns] : []),
    ...d.filters.map((f) => f.field).filter((k) => outside(k, 'Filter')),
    ...d.measures.filter((m) => !source.measures.includes(m)),
  ];
  return [...new Set(keys)];
}

/** Where a problem sits on the form, so its message can be put beside the right section. */
export type DefinitionSection = 'dimensions' | 'measures' | 'filters' | 'columns' | 'output' | 'sort' | 'date';

export interface DefinitionProblem {
  section: DefinitionSection;
  message: string;
}

/**
 * What would make the server refuse the definition, said before it is sent (ReportDefinitionValidator). The form already
 * keeps most combinations out; these are the choices the user must still make.
 */
export function definitionProblems(d: Definition, source: ReportSource | undefined): DefinitionProblem[] {
  const problems: DefinitionProblem[] = [];
  if (!source) return [{ section: 'output', message: 'Choose what to count.' }];
  if (d.output === 'Rows') {
    if (d.rowFields.length === 0) problems.push({ section: 'columns', message: 'Choose at least one column.' });
    if (d.rowFields.length > limits.maxRowFields)
      problems.push({ section: 'columns', message: `Choose at most ${limits.maxRowFields} columns.` });
  } else {
    if (d.measures.length === 0) problems.push({ section: 'measures', message: 'Choose at least one measure.' });
    if (d.measures.length > limits.maxMeasures)
      problems.push({ section: 'measures', message: `Choose at most ${limits.maxMeasures} measures.` });
    const dimensions = d.rows.length + (d.columns && d.columns !== periodColumns ? 1 : 0);
    if (dimensions > limits.maxDimensions)
      problems.push({
        section: 'dimensions',
        message: `A report has at most ${limits.maxDimensions} dimensions, plus the period.`,
      });
    if (d.output === 'BarChart' && d.rows.length !== 1)
      problems.push({ section: 'dimensions', message: 'A bar chart shows one dimension: choose its rows.' });
  }
  // D26: a code group dimension lists the groups its filter names, never every group there is.
  if (
    [...d.rows, d.columns].includes(codeGroupField) &&
    !d.filters.some((f) => f.field === codeGroupField && f.values.length > 0)
  )
    problems.push({
      section: 'filters',
      message: 'Rows or columns of agency code groups show the groups a code group filter names: add that filter.',
    });
  if (d.filters.length > limits.maxFilters)
    problems.push({ section: 'filters', message: `Filter on at most ${limits.maxFilters} fields.` });
  for (const f of d.filters) {
    if (f.values.length === 0)
      problems.push({
        section: 'filters',
        message: `Choose at least one value of ${(fieldOf(source, f.field)?.label ?? f.field).toLowerCase()}, or remove the filter.`,
      });
  }
  const values = d.filters.reduce((n, f) => n + f.values.length, 0);
  if (values > limits.maxFilterValues)
    problems.push({
      section: 'filters',
      message: `The filters hold at most ${limits.maxFilterValues} values together.`,
    });
  else if (
    d.filters.reduce((n, f) => n + f.values.reduce((m, v) => m + writtenLength(v), 0), 0) > limits.maxFilterCharacters
  )
    problems.push({
      section: 'filters',
      message: 'The filters hold too many long values together (an officer counts about 40 characters): choose fewer.',
    });
  return problems;
}

/** The definition as it is sent: a grouping only with period columns, columns of its own only for a list. */
export function toRequest(d: Definition): ReportDefinition {
  const list = d.output === 'Rows';
  return {
    source: d.source,
    output: d.output,
    rows: list ? [] : d.rows,
    columns: list ? null : d.columns,
    grouping: !list && d.columns === periodColumns ? (d.grouping ?? 'Month') : null,
    measures: list ? [] : d.measures,
    dateField: d.dateField,
    filters: d.filters.map((f) => ({ field: f.field, values: f.values })),
    sortBy: d.sortBy,
    sortDescending: d.sortBy ? d.sortDescending : false,
    rowFields: list ? d.rowFields : [],
  };
}

/** Whether two definitions run the same report (compared as they are sent). */
export const sameDefinition = (a: Definition, b: Definition) =>
  JSON.stringify(toRequest(a)) === JSON.stringify(toRequest(b));

/**
 * How a filter's values are chosen:
 * - `values`: the field's closed list (the catalog's values);
 * - `units`: the agency's units (GET /units, config.read);
 * - `codeGroups`: the code groups the reader may use (D26);
 * - `charges`: the charge catalogue's picker (charge.read);
 * - `courts`: the Court picklist;
 * - `people`: officers and investigators, from the list of those on the records the reader may open (GET
 *   /reports/officers and /reports/investigators, reports.officer and reports.build; spec Review "PR 8", item 4);
 * - `text`: typed codes, separated by commas (ZIP codes, cities, NIBRS and DPS codes, levels, numbers): each a code the
 *   audit row keeps, never typed text about a person (D24; ReportFieldDefinition.Accepts checks its shape);
 * - `kept`: a field this reader's catalog no longer offers; a filter on it that a saved report holds is kept as it is,
 *   or removed.
 */
export type FilterEditor = 'values' | 'units' | 'codeGroups' | 'charges' | 'courts' | 'people' | 'text' | 'kept';

const unitFields = new Set(['owning-unit', 'assigned-unit']);
/** The fields whose values are charge ids of the agency's catalogue. */
export const chargeFields = new Set(['charge', 'most-serious-charge']);
/** The fields whose values are officers (D16) and investigators (D17), listed by GET /reports/officers and /investigators. */
export const peopleFields = new Set(['officer', 'investigator']);
/** Fields whose typed codes are written in capitals (NIBRS codes such as 13A, DPS level codes such as F1). */
const upperFields = new Set([
  'offense-code',
  'nibrs-code',
  'most-serious-nibrs-code',
  'nibrs-arrest-offense',
  'charge-level',
  'most-serious-level',
]);

export function filterEditor(field: Pick<ReportField, 'key' | 'values'>): FilterEditor {
  if (field.values && field.values.length > 0) return 'values';
  if (field.key === codeGroupField) return 'codeGroups';
  if (unitFields.has(field.key)) return 'units';
  if (chargeFields.has(field.key)) return 'charges';
  if (field.key === 'court') return 'courts';
  if (peopleFields.has(field.key)) return 'people';
  return 'text';
}

/**
 * The characters a filter value takes in the audit row's criteria (SavedReports.WrittenLength): JSON written with the
 * server's default encoder, which writes a character outside printable ASCII, and a quotation mark, apostrophe, <, >, &,
 * + or backtick, as six (\u00F1), and a backslash as two.
 */
export function writtenLength(value: string): number {
  let n = 0;
  for (let i = 0; i < value.length; i++) {
    const c = value.charCodeAt(i);
    if (c === 0x5c) n += 2;
    else if (c < 0x20 || c > 0x7e || '"\'<>&+`'.includes(value[i] ?? '')) n += 6;
    else n += 1;
  }
  return n;
}

/** Typed codes as a filter's values: split at commas, trimmed, duplicates dropped, NIBRS and level codes in capitals. */
export function typedValues(fieldKey: string, text: string): string[] {
  const values = text
    .split(',')
    .map((v) => v.trim())
    .filter(Boolean)
    .map((v) => (upperFields.has(fieldKey) ? v.toUpperCase() : v));
  return [...new Set(values)];
}

/** The definition with a filter's values replaced (an empty list keeps the filter, so the form can say it needs one). */
export function withFilter(d: Definition, field: string, values: string[]): Definition {
  const filters: ReportFilter[] = d.filters.some((f) => f.field === field)
    ? d.filters.map((f) => (f.field === field ? { field, values } : f))
    : [...d.filters, { field, values }];
  return { ...d, filters };
}

export const withoutFilter = (d: Definition, field: string): Definition => ({
  ...d,
  filters: d.filters.filter((f) => f.field !== field),
});

/**
 * Text in capitals as .NET's ToUpperInvariant writes it, so a badge the server matches is spelt the same here: letter by
 * letter, leaving a letter whose capital is more than one letter (JavaScript writes "ß" as "SS", .NET leaves it) and the
 * dotless "ı", which .NET leaves too. A few Greek letters with iota subscript and letters newer than .NET's Unicode tables
 * still differ; badges are ASCII in practice, where both agree.
 */
const upperInvariant = (text: string): string =>
  Array.from(text, (c) => {
    if (c === '\u0131') return c;
    const upper = c.toUpperCase();
    return Array.from(upper).length === 1 ? upper : c;
  }).join('');

/**
 * A charge, officer or investigator value as the server spells it (BuilderRuns.Canonical) and as its lists key it: an id in
 * lower case, a badge trimmed and in capitals with the key separator written as "/". A saved report keeps the spelling it
 * was saved with (a client of the API may send "badge:ab12" or an id in capitals), so the screen matches by this.
 */
export function canonicalValue(field: string, value: string): string {
  const text = value.trim();
  if (text === 'none') return text;
  if (chargeFields.has(field) || field === 'investigator') return text.toLowerCase();
  if (field === 'officer') {
    if (text.startsWith('name:')) return `name:${text.slice(5).toLowerCase()}`;
    if (text.startsWith('badge:')) return `badge:${upperInvariant(text.slice(6).trim()).replaceAll('|', '/')}`;
  }
  return value;
}

/**
 * The values a definition's people filter holds, for the server to name: not "none", which the screen names itself, each
 * once and sorted, so a visit asks once. As saved, so within the server's limits (SavedReports): the server spells them
 * as its filter matches them.
 */
export const peopleKeysOf = (d: Definition | undefined, field: 'officer' | 'investigator'): string[] =>
  [
    ...new Set(
      (d?.filters ?? [])
        .filter((f) => f.field === field)
        .flatMap((f) => f.values)
        .filter((v) => v.trim() !== '' && v.trim() !== 'none'),
    ),
  ].sort();

const emptyId = '00000000-0000-0000-0000-000000000000';

/**
 * The charge ids a definition's charge filters hold, as the server spells them: not "none", and not the empty id, which
 * names no charge and which the lookup refuses (a whole request refused would leave every charge unnamed).
 */
export const chargeIdsOf = (d: Definition | undefined): string[] =>
  [
    ...new Set(
      (d?.filters ?? [])
        .filter((f) => chargeFields.has(f.field))
        .flatMap((f) => f.values.map((v) => canonicalValue(f.field, v)).filter((v) => v !== 'none' && v !== emptyId)),
    ),
  ].sort();

/** "Offense by FBI category": what the rows of the result are, by the definition's dimension labels. */
export function rowsLabel(d: Definition, source: ReportSource | undefined): string {
  const labels = d.rows.map((k) => fieldOf(source, k)?.label ?? k);
  return labels.length > 0 ? labels.join(' and ') : 'All records';
}
