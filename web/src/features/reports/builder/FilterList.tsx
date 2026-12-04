// A custom report's filters (D24): each a field of the source and the values it is one of, one filter per field, no
// free text. A coded field's values are its catalog list; units, code groups, charges and courts are chosen from their
// lists; ZIP codes, cities, NIBRS and DPS codes, charge levels and numbers are typed, separated by commas, and the server
// checks each value's shape (ReportFieldDefinition.Accepts). Officers and investigators cannot be chosen here (their
// keys are ids the screen has no list of): a saved report's filter on them is kept as it is, or removed.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Plus, X } from 'lucide-react';
import { picklistQuery } from '../../../api/lookups';
import { Button } from '../../../components/Button';
import { ChargePicker } from '../../../components/ChargePicker';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import type { CodeGroup, ReportField, ReportSource } from './api';
import {
  canUse,
  fieldOf,
  filterEditor,
  limits,
  typedValues,
  withFilter,
  withoutFilter,
  type Definition,
} from './definition';
import styles from './builder.module.css';

export interface Option {
  id: string;
  label: string;
}

export interface FilterListProps {
  definition: Definition;
  source: ReportSource;
  onChange: (next: Definition) => void;
  /** The agency's units (config.read); undefined where the reader may not list them. */
  units: Option[] | undefined;
  /** The code groups the reader may use, for this source's kinds. */
  codeGroups: CodeGroup[];
  /** The reader may search the charge catalogue (charge.read). */
  canPickCharges: boolean;
  /** Labels of charges chosen on this screen, by id (the catalogue gives none for an id read back from a saved report). */
  chargeLabels: Map<string, string>;
  onChargeChosen: (id: string, label: string) => void;
  /** Problems of the filters, said under the section. */
  problems: string[];
}

export function FilterList({
  definition,
  source,
  onChange,
  units,
  codeGroups,
  canPickCharges,
  chargeLabels,
  onChargeChosen,
  problems,
}: FilterListProps) {
  const used = new Set(definition.filters.map((f) => f.field));
  const offered = source.fields.filter(
    (f) => canUse(f, 'Filter') && !used.has(f.key) && addable(f, units, canPickCharges),
  );
  const [adding, setAdding] = useState<string | undefined>(undefined);
  const chosen = adding && offered.some((f) => f.key === adding) ? adding : offered[0]?.key;

  return (
    <fieldset className={styles.section} id="builder-filters" aria-describedby="builder-filters-help">
      <legend className={styles.legend}>Filters</legend>
      <p id="builder-filters-help" className={styles.help}>
        Each filter keeps the records whose field is one of the values you choose. With none, every record you may open
        in the period is counted.
      </p>
      {problems.length > 0 && (
        <ul className={styles.sectionErrors}>
          {problems.map((p) => (
            <li key={p}>{p}</li>
          ))}
        </ul>
      )}
      {definition.filters.length > 0 && (
        <ul className={styles.filterList}>
          {definition.filters.map((f) => {
            const field = fieldOf(source, f.field);
            const label = field?.label ?? f.field;
            return (
              <li key={f.field} className={styles.filterItem}>
                <div className={styles.filterHead}>
                  <span className={styles.filterName}>{label}</span>
                  <Button variant="quiet" onPress={() => onChange(withoutFilter(definition, f.field))}>
                    <X aria-hidden="true" />
                    Remove <span className="sr-only">the filter on {label.toLowerCase()}</span>
                  </Button>
                </div>
                <FilterValues
                  field={field}
                  fieldKey={f.field}
                  values={f.values}
                  onChange={(values) => onChange(withFilter(definition, f.field, values))}
                  units={units}
                  codeGroups={codeGroups}
                  canPickCharges={canPickCharges}
                  chargeLabels={chargeLabels}
                  onChargeChosen={onChargeChosen}
                />
              </li>
            );
          })}
        </ul>
      )}
      {offered.length > 0 && definition.filters.length < limits.maxFilters && chosen && (
        <div className={styles.addFilter}>
          <SelectField
            label="Add a filter on"
            options={offered.map((f) => ({ id: f.key, label: f.label }))}
            selectedKey={chosen}
            onSelectionChange={setAdding}
          />
          <Button onPress={() => onChange(withFilter(definition, chosen, []))}>
            <Plus aria-hidden="true" />
            Add filter
          </Button>
        </div>
      )}
    </fieldset>
  );
}

/** A field this reader can choose values of here. */
function addable(field: ReportField, units: Option[] | undefined, canPickCharges: boolean) {
  switch (filterEditor(field)) {
    case 'units':
      return !!units && units.length > 0;
    case 'charges':
      return canPickCharges;
    case 'kept':
      return false;
    default:
      return true;
  }
}

function FilterValues({
  field,
  fieldKey,
  values,
  onChange,
  units,
  codeGroups,
  canPickCharges,
  chargeLabels,
  onChargeChosen,
}: {
  field: ReportField | undefined;
  fieldKey: string;
  values: string[];
  onChange: (values: string[]) => void;
  units: Option[] | undefined;
  codeGroups: CodeGroup[];
  canPickCharges: boolean;
  chargeLabels: Map<string, string>;
  onChargeChosen: (id: string, label: string) => void;
}) {
  const label = field?.label ?? fieldKey;
  // A field the catalog no longer offers this reader: its values are kept as they are, or the filter removed.
  const editor = field ? filterEditor(field) : 'kept';
  switch (editor) {
    case 'values':
      return (
        <Checklist
          legend={label}
          options={field?.values?.map((v) => ({ id: v.key, label: v.label })) ?? []}
          values={values}
          onChange={onChange}
        />
      );
    case 'units':
      return units ? (
        <Checklist
          legend={label}
          description="Each unit takes the units beneath it."
          options={units}
          values={values}
          onChange={onChange}
        />
      ) : (
        <Kept values={values} reason="You may not list the agency's units, so they cannot be changed here." />
      );
    case 'codeGroups':
      return codeGroups.length > 0 ? (
        <Checklist
          legend={label}
          options={codeGroups.map((g) => ({ id: g.id, label: `${g.name} (${g.kind === 'Nibrs' ? 'NIBRS' : 'DPS'})` }))}
          values={values}
          onChange={onChange}
        />
      ) : (
        <p className={styles.help}>
          There are no code groups you may use. Make one under Reports, Code groups.
          {values.length > 0 && ` This filter names ${values.length} you may not use.`}
        </p>
      );
    case 'courts':
      return <CourtValues legend={label} values={values} onChange={onChange} />;
    case 'charges':
      return (
        <div className={styles.chargeValues}>
          {values.length > 0 && (
            <ul className={styles.chips} aria-label={`${label}: chosen`}>
              {values.map((v) => {
                const name = v === 'none' ? 'No charge' : (chargeLabels.get(v) ?? 'A charge chosen earlier');
                return (
                  <li key={v} className={styles.chip}>
                    <span>{name}</span>
                    <Button
                      variant="quiet"
                      aria-label={`Remove ${name}`}
                      onPress={() => onChange(values.filter((x) => x !== v))}
                    >
                      <X aria-hidden="true" />
                    </Button>
                  </li>
                );
              })}
            </ul>
          )}
          {canPickCharges && values.length < limits.maxFilterValues && (
            <ChargePicker
              id={`builder-filter-${fieldKey}`}
              label={`Add a ${label.toLowerCase().replace(/ \(d8\)$/, '')}`}
              effectiveOn={undefined}
              description="Words, a statute or a code, among the charges in effect today."
              isChosen={(id) => values.includes(id)}
              onChoose={(c) => {
                if (values.includes(c.id)) return;
                onChargeChosen(c.id, c.offenseName);
                onChange([...values, c.id]);
              }}
            />
          )}
        </div>
      );
    case 'text':
      return (
        <TypedValues
          fieldKey={fieldKey}
          label={label}
          valuesAre={field?.valuesAre}
          values={values}
          onChange={onChange}
        />
      );
    default:
      return <Kept values={values} reason="Its values cannot be chosen on this screen; they are kept as saved." />;
  }
}

/** Checkboxes of a field's values, in a labelled group; a long list scrolls inside its box. */
function Checklist({
  legend,
  description,
  options,
  values,
  onChange,
}: {
  legend: string;
  description?: string;
  options: Option[];
  values: string[];
  onChange: (values: string[]) => void;
}) {
  const full = values.length >= limits.maxFilterValues;
  return (
    <fieldset className={styles.checklist}>
      <legend className="sr-only">{legend}: values</legend>
      {description && <p className={styles.help}>{description}</p>}
      <div className={options.length > 12 ? `${styles.checks} ${styles.checksLong}` : styles.checks}>
        {options.map((o) => {
          const on = values.includes(o.id);
          return (
            <CheckboxField
              key={o.id}
              label={o.label}
              isSelected={on}
              isDisabled={!on && full}
              onChange={(selected) => onChange(selected ? [...values, o.id] : values.filter((v) => v !== o.id))}
            />
          );
        })}
      </div>
    </fieldset>
  );
}

/** The agency's courts (the Court picklist), as citations choose them. */
function CourtValues({
  legend,
  values,
  onChange,
}: {
  legend: string;
  values: string[];
  onChange: (v: string[]) => void;
}) {
  const { data, error } = useQuery(picklistQuery('Court'));
  if (error)
    return <Kept values={values} reason="The agency's courts could not be read, so they cannot be changed here." />;
  if (!data)
    return (
      <p role="status" className={styles.help}>
        Loading the courts…
      </p>
    );
  return (
    <Checklist
      legend={legend}
      options={[...data.map((c) => ({ id: c.id, label: c.label ?? c.id })), { id: 'none', label: 'No court' }]}
      values={values}
      onChange={onChange}
    />
  );
}

/** Codes typed and separated by commas; the text stays as typed while the values follow it. */
function TypedValues({
  fieldKey,
  label,
  valuesAre,
  values,
  onChange,
}: {
  fieldKey: string;
  label: string;
  valuesAre: string | null | undefined;
  values: string[];
  onChange: (values: string[]) => void;
}) {
  const [typed, setTyped] = useState({ text: values.join(', '), values: values.join('\n') });
  // Values replaced from outside (the newest saved version after a 409, a save's answer) bring their own text, so the
  // box never shows codes the filter no longer holds, nor writes them back on the next keystroke.
  const current = values.join('\n');
  if (typed.values !== current) setTyped({ text: values.join(', '), values: current });
  return (
    <TextField
      label={`${label}: values`}
      description={`${valuesAre ? `${valuesAre}, ` : ''}separated by commas.`}
      value={typed.text}
      maxLength={1600}
      mono
      onChange={(t) => {
        const next = typedValues(fieldKey, t);
        setTyped({ text: t, values: next.join('\n') });
        onChange(next);
      }}
    />
  );
}

function Kept({ values, reason }: { values: string[]; reason: string }) {
  return (
    <p className={styles.help}>
      {values.length === 0
        ? 'No values you may read.'
        : `${values.length.toLocaleString()} ${values.length === 1 ? 'value' : 'values'}. `}
      {reason}
    </p>
  );
}
