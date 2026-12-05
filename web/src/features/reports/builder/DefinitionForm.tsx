// The builder's form (spec "UI (React)": source, dimensions, measures, filters, sort and output; D22 to D24). Every
// choice comes from the reader's field catalog, so a field whose permission the reader lacks is not offered (the server
// leaves it out of their catalog); the form keeps the combinations the server refuses out of reach (a bar chart has one
// dimension, a line chart the period, a list its own columns), and says what is still missing beside its section.
// Nothing runs as the fields change.
import type { ReportMeasure, ReportPeriodGrouping } from '../api';
import { groupingLabels, groupings } from '../reportSearch';
import { CheckboxField, SelectField } from '../../../components/fields';
import type { CodeGroup, ReportOutput, ReportSource } from './api';
import {
  canUse,
  codeGroupField,
  dateSort,
  fieldOf,
  fitSort,
  limits,
  newDefinition,
  periodColumns,
  sortChoices,
  withOutput,
  type Definition,
  type DefinitionSection,
} from './definition';
import { FilterList, type Option, type PeopleChoices } from './FilterList';
import styles from './builder.module.css';

export const outputLabels: Record<ReportOutput, string> = {
  Table: 'Table',
  BarChart: 'Bar chart, with its table',
  LineChart: 'Line chart over the period, with its table',
  Rows: 'List of records',
};
const outputs = Object.keys(outputLabels) as ReportOutput[];

const none = 'none';
const reportOrder = 'report-order';
const ascending = 'ascending';
const descending = 'descending';

export interface DefinitionFormProps {
  definition: Definition;
  sources: ReportSource[];
  measures: readonly ReportMeasure[];
  onChange: (next: Definition) => void;
  problems: { section: DefinitionSection; message: string }[];
  units: Option[] | undefined;
  codeGroups: CodeGroup[];
  canPickCharges: boolean;
  chargeLabels: Map<string, string>;
  onChargeChosen: (id: string, label: string) => void;
  canPickPeople: boolean;
  people: PeopleChoices;
}

export function DefinitionForm({
  definition: d,
  sources,
  measures,
  onChange,
  problems,
  units,
  codeGroups,
  canPickCharges,
  chargeLabels,
  onChargeChosen,
  canPickPeople,
  people,
}: DefinitionFormProps) {
  const source = sources.find((s) => s.key === d.source);
  if (!source) return null;
  const said = (section: DefinitionSection) => problems.filter((p) => p.section === section).map((p) => p.message);
  const set = (change: Partial<Definition>) => onChange(fitSort({ ...d, ...change }, source));
  const list = d.output === 'Rows';
  const dimensions = source.fields.filter((f) => canUse(f, 'Dimension'));
  const options = (except: (string | null)[]) =>
    dimensions.filter((f) => !except.includes(f.key)).map((f) => ({ id: f.key, label: f.label }));
  const measureTitle = (key: string) => measures.find((m) => m.key === key);
  const columnIsDimension = !!d.columns && d.columns !== periodColumns;
  const sorts = sortChoices(d, source);
  const byDate = list && (!d.sortBy || d.sortBy === dateSort);
  const groupsForSource = codeGroups.filter(
    (g) => g.kind === 'Nibrs' || source.key === 'arrest-charges' || source.key === 'violations',
  );

  return (
    <div className={styles.form}>
      <fieldset className={styles.section} id="builder-output">
        <legend className={styles.legend}>What to count</legend>
        <div className={styles.grid}>
          <SelectField
            label="Records"
            description={source.grain}
            options={sources.map((s) => ({ id: s.key, label: s.label }))}
            selectedKey={d.source}
            onSelectionChange={(key) => {
              const next = sources.find((s) => s.key === key);
              if (next && key !== d.source) onChange(withOutput(newDefinition(next), d.output, next));
            }}
          />
          <SelectField
            label="Show as"
            options={outputs.map((o) => ({ id: o, label: outputLabels[o] }))}
            selectedKey={d.output}
            onSelectionChange={(o) => onChange(withOutput(d, o as ReportOutput, source))}
          />
          {source.dateFields.length > 0 && (
            <SelectField
              label="Dated by"
              description={upperFirst(
                source.dateFields.find((f) => f.key === (d.dateField ?? source.dateFields[0]?.key))?.describes,
              )}
              options={source.dateFields.map((f) => ({ id: f.key, label: f.label }))}
              selectedKey={d.dateField ?? source.dateFields[0]?.key}
              onSelectionChange={(dateField) => set({ dateField })}
            />
          )}
        </div>
      </fieldset>

      {!list && (
        <fieldset className={styles.section} id="builder-dimensions">
          <legend className={styles.legend}>Rows and columns</legend>
          <SectionErrors messages={said('dimensions')} />
          <div className={styles.grid}>
            <SelectField
              label="Rows"
              description={
                fieldOf(source, d.rows[0])?.byNameOnly
                  ? 'Listed by name only, never ranked by a count.'
                  : d.output === 'BarChart'
                    ? 'One bar for each.'
                    : undefined
              }
              options={[
                ...(d.output === 'BarChart' ? [] : [{ id: none, label: 'None: one row of totals' }]),
                ...options([d.columns]),
              ]}
              selectedKey={d.rows[0] ?? none}
              onSelectionChange={(key) =>
                set({ rows: key === none ? [] : [key, ...d.rows.slice(1).filter((r) => r !== key)] })
              }
            />
            {d.output === 'Table' && d.rows.length > 0 && !columnIsDimension && (
              <SelectField
                label="Then by"
                description="Each row is then a pair of values."
                options={[{ id: none, label: 'Nothing more' }, ...options([d.rows[0] ?? null, d.columns])]}
                selectedKey={d.rows[1] ?? none}
                onSelectionChange={(key) =>
                  set({ rows: key === none ? d.rows.slice(0, 1) : [...d.rows.slice(0, 1), key] })
                }
              />
            )}
            {d.output === 'Table' && (
              <SelectField
                label="Columns"
                options={[
                  { id: none, label: 'None' },
                  { id: periodColumns, label: 'The period' },
                  ...(d.rows.length < limits.maxDimensions ? options(d.rows) : []),
                ]}
                selectedKey={d.columns ?? none}
                onSelectionChange={(key) =>
                  set({
                    columns: key === none ? null : key,
                    grouping: key === periodColumns ? (d.grouping ?? 'Month') : null,
                  })
                }
              />
            )}
            {d.columns === periodColumns && (
              <SelectField
                label={d.output === 'LineChart' ? 'Points of the line, by' : 'Periods of'}
                options={groupings.map((g) => ({ id: g, label: groupingLabels[g] }))}
                selectedKey={d.grouping ?? 'Month'}
                onSelectionChange={(g) => set({ grouping: g as ReportPeriodGrouping })}
              />
            )}
          </div>
          {[...d.rows, d.columns].includes(codeGroupField) && (
            <p className={styles.help}>The rows are the code groups the code group filter names.</p>
          )}
        </fieldset>
      )}

      {!list ? (
        <fieldset className={styles.section} id="builder-measures">
          <legend className={styles.legend}>Measures</legend>
          <p className={styles.help}>
            Choose up to {limits.maxMeasures}. Each has a table of its own where there are columns.
          </p>
          <SectionErrors messages={said('measures')} />
          <div className={styles.checks}>
            {source.measures.map((key) => {
              const m = measureTitle(key);
              const on = d.measures.includes(key);
              return (
                <CheckboxField
                  key={key}
                  label={m?.title ?? key}
                  isSelected={on}
                  isDisabled={!on && d.measures.length >= limits.maxMeasures}
                  onChange={(selected) =>
                    set({ measures: selected ? [...d.measures, key] : d.measures.filter((x) => x !== key) })
                  }
                />
              );
            })}
          </div>
        </fieldset>
      ) : (
        <fieldset className={styles.section} id="builder-columns">
          <legend className={styles.legend}>Columns of the list</legend>
          <p className={styles.help}>
            Each row names its record, links to it and gives its date. Choose up to {limits.maxRowFields} more columns.
            A column you may not read is left out and named.
          </p>
          <SectionErrors messages={said('columns')} />
          <div className={styles.checks}>
            {source.fields
              .filter((f) => canUse(f, 'Row'))
              .map((f) => {
                const on = d.rowFields.includes(f.key);
                return (
                  <CheckboxField
                    key={f.key}
                    label={f.label}
                    isSelected={on}
                    isDisabled={!on && d.rowFields.length >= limits.maxRowFields}
                    onChange={(selected) =>
                      set({ rowFields: selected ? [...d.rowFields, f.key] : d.rowFields.filter((x) => x !== f.key) })
                    }
                  />
                );
              })}
          </div>
        </fieldset>
      )}

      <FilterList
        definition={d}
        source={source}
        onChange={(next) => onChange(fitSort(next, source))}
        units={units}
        codeGroups={groupsForSource}
        canPickCharges={canPickCharges}
        chargeLabels={chargeLabels}
        onChargeChosen={onChargeChosen}
        canPickPeople={canPickPeople}
        people={people}
        problems={said('filters')}
      />

      <fieldset className={styles.section} id="builder-sort">
        <legend className={styles.legend}>Order</legend>
        <div className={styles.grid}>
          <SelectField
            label="Sort by"
            options={
              list
                ? [
                    { id: reportOrder, label: 'Date' },
                    ...d.rowFields.map((k) => ({ id: k, label: fieldOf(source, k)?.label ?? k })),
                  ]
                : [
                    { id: reportOrder, label: "The rows' own order" },
                    ...[...sorts].map((k) => ({
                      id: k,
                      label: fieldOf(source, k)?.label ?? measureTitle(k)?.title ?? k,
                    })),
                  ]
            }
            selectedKey={d.sortBy && d.sortBy !== dateSort ? d.sortBy : reportOrder}
            onSelectionChange={(key) => set({ sortBy: key === reportOrder ? (list ? dateSort : null) : key })}
            description={
              !list && [...d.rows, d.columns].some((k) => fieldOf(source, k)?.byNameOnly)
                ? 'Officers and investigators are listed by name, never ranked by a count.'
                : undefined
            }
          />
          {(list || d.sortBy) && (
            <SelectField
              label="Direction"
              options={[
                { id: ascending, label: byDate ? 'Oldest first' : 'Ascending (A to Z, lowest first)' },
                { id: descending, label: byDate ? 'Newest first' : 'Descending (Z to A, highest first)' },
              ]}
              selectedKey={d.sortDescending ? descending : ascending}
              onSelectionChange={(key) =>
                set({ sortDescending: key === descending, sortBy: d.sortBy ?? (list ? dateSort : null) })
              }
            />
          )}
        </div>
      </fieldset>
    </div>
  );
}

function SectionErrors({ messages }: { messages: string[] }) {
  if (messages.length === 0) return null;
  return (
    <ul className={styles.sectionErrors}>
      {messages.map((m) => (
        <li key={m}>{m}</li>
      ))}
    </ul>
  );
}

/** "When the offense occurred…" from the counting note's "when the offense occurred…". */
const upperFirst = (text: string | undefined) => (text ? text.charAt(0).toUpperCase() + text.slice(1) : undefined);
