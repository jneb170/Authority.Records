// A custom report's definition in words, for a reader who runs it but does not build (a sharee with reports.run only,
// whose catalog holds no builder sources) or who may not change it (a filter's values withheld from them, Review "PR 7",
// item 14). Labels come from the reader's catalog where it has the field; otherwise the catalog key is shown as words.
// A filter's values are named by their labels where the screen knows them (a charge's name for a holder of
// charge.read; an officer's or investigator's for a holder of reports.officer and the list's source reads, from the whole
// list with reports.build and from the filter's own values without it, the owner's ruling on #496), and counted where it
// does not, never shown as ids.
import type { ReportMeasure } from '../api';
import { groupingLabels } from '../reportSearch';
import type { CodeGroup, ReportSource } from './api';
import { outputLabels } from './DefinitionForm';
import { canonicalValue, chargeFields, fieldOf, peopleFields, periodColumns, type Definition } from './definition';
import { noPerson, type Option, type PeopleChoices } from './FilterList';
import styles from './builder.module.css';
import { Dd, StandIn } from '../../../components/Value';

/** "arrest-charges" → "Arrest charges". */
export const keyWords = (key: string) => {
  const words = key.replace(/-/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
};

export function DefinitionSummary({
  definition: d,
  source,
  measures,
  units,
  codeGroups,
  chargeLabels,
  people,
}: {
  definition: Definition;
  source: ReportSource | undefined;
  measures: readonly ReportMeasure[];
  units: Option[] | undefined;
  codeGroups: CodeGroup[];
  /** Charge names by id, where the reader may read them. */
  chargeLabels?: Map<string, string>;
  /** The officers and investigators by filter field, where the reader may list them and the list has been read. */
  people?: PeopleChoices;
}) {
  const label = (key: string) => fieldOf(source, key)?.label ?? keyWords(key);
  const measure = (key: string) => measures.find((m) => m.key === key)?.title ?? keyWords(key);
  const labelOf = (field: string, k: string): string | undefined => {
    if (chargeFields.has(field)) return k === 'none' ? 'No charge' : chargeLabels?.get(canonicalValue(field, k));
    if (peopleFields.has(field)) {
      const kind = field === 'investigator' ? 'investigator' : 'officer';
      const listed = people?.[kind];
      if (k === 'none') return noPerson[kind];
      return Array.isArray(listed) ? listed.find((o) => o.id === canonicalValue(field, k))?.label : undefined;
    }
    return undefined;
  };
  const values = (field: string, keys: string[]) => {
    const known = keys.map((k) => {
      const f = fieldOf(source, field);
      return (
        labelOf(field, k) ??
        f?.values?.find((v) => v.key === k)?.label ??
        units?.find((u) => u.id === k)?.label ??
        codeGroups.find((g) => g.id === k)?.name ??
        (f?.values || /^[0-9a-f-]{36}$/i.test(k) || /^(name|badge):/.test(k) ? undefined : k)
      );
    });
    const named = known.filter((k): k is string => !!k);
    const unnamed = keys.length - named.length;
    return [...named, ...(unnamed > 0 ? [`${unnamed} more ${unnamed === 1 ? 'value' : 'values'}`] : [])].join(', ');
  };
  const date = source?.dateFields.find((f) => f.key === (d.dateField ?? source.dateFields[0]?.key));
  const list = d.output === 'Rows';

  return (
    <section className={styles.section} aria-labelledby="builder-summary">
      <h2 id="builder-summary" className={styles.legend}>
        How this report counts
      </h2>
      <dl className={styles.summary}>
        <div>
          <dt>Records</dt>
          <Dd>{source?.label ?? keyWords(d.source)}</Dd>
        </div>
        <div>
          <dt>Shown as</dt>
          <Dd>{outputLabels[d.output]}</Dd>
        </div>
        <div>
          <dt>Dated by</dt>
          <Dd>{date?.label ?? (d.dateField ? keyWords(d.dateField) : 'Its first date')}</Dd>
        </div>
        {!list && (
          <>
            <div>
              <dt>Rows</dt>
              <Dd>{d.rows.length > 0 ? d.rows.map(label).join(', then ') : <StandIn>One row of totals</StandIn>}</Dd>
            </div>
            <div>
              <dt>Columns</dt>
              <Dd>
                {d.columns === periodColumns ? (
                  `The period, by ${groupingLabels[d.grouping ?? 'Month'].toLowerCase()}`
                ) : d.columns ? (
                  label(d.columns)
                ) : (
                  <StandIn>None</StandIn>
                )}
              </Dd>
            </div>
            <div>
              <dt>Measures</dt>
              <Dd>{d.measures.map(measure).join(', ')}</Dd>
            </div>
          </>
        )}
        {list && (
          <div>
            <dt>Columns of the list</dt>
            <Dd>{d.rowFields.map(label).join(', ')}</Dd>
          </div>
        )}
        <div>
          <dt>Filters</dt>
          <Dd>
            {d.filters.length === 0 ? (
              <StandIn>None</StandIn>
            ) : (
              <ul className={styles.summaryList}>
                {d.filters.map((f) => (
                  <li key={f.field}>
                    {label(f.field)}: {f.values.length > 0 ? values(f.field, f.values) : 'values not shown to you'}
                  </li>
                ))}
              </ul>
            )}
          </Dd>
        </div>
        {d.sortBy && (
          <div>
            <dt>Sorted by</dt>
            <Dd>
              {d.sortBy === 'date' ? 'Date' : fieldOf(source, d.sortBy) ? label(d.sortBy) : measure(d.sortBy)}
              {d.sortDescending ? ', descending' : ''}
            </Dd>
          </div>
        )}
      </dl>
    </section>
  );
}
