// The setup's steps for the agency's roles and units (roadmap 1.3R PR 9, R22). An agency starts with every standard role and no
// unit, so the commonest one presses Next on both. The roles step takes a role's name and whether the agency starts with it; what a
// role lets its people do is the Roles page's, once the agency is set up. The server refuses what may not be (SetupStructureRules).
import { useEffect, useRef, useState } from 'react';
import { useController, useFieldArray, useWatch, type Control } from 'react-hook-form';
import { Plus, Trash2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField } from '../../components/fields';
import { FormTextField, fieldId } from '../../components/form';
import { limits } from '../admin/structureForms';
import type { SetupDefaults } from './api';
import {
  blankUnit,
  formId,
  givenUnits,
  maxUnits,
  roleNameLabel,
  roleNameLimits,
  unitLabel,
  type SetupValues,
} from './setupForm';
import styles from './agencies.module.css';

interface StepProps {
  defaults: SetupDefaults;
  control: Control<SetupValues>;
}

export function RolesStep({ defaults, control }: StepProps) {
  const rows = useWatch({ control, name: 'agencyRoles' });
  // The roles whose name is being given: those that had one when the step opened, and each one asked for since.
  const [naming, setNaming] = useState(() => new Set(rows.filter((r) => r.name.trim()).map((r) => r.role)));
  const [asked, setAsked] = useState<string>();
  return (
    <fieldset className={styles.group}>
      <legend className="sr-only">Roles the agency starts with</legend>
      <p className={styles.muted}>
        Untick a role the agency won’t use: it starts retired, and the Roles page can bring it back.
      </p>
      <ul className={styles.roleRows}>
        {rows.map((row, i) => (
          <RoleLine
            key={row.role}
            index={i}
            control={control}
            {...about(defaults, row.role)}
            isNamed={naming.has(row.role)}
            focus={asked === row.role}
            onName={() => {
              setNaming(new Set(naming).add(row.role));
              setAsked(row.role);
            }}
            onTicked={() => {
              // The focus stays on the box, and a name nobody typed is not asked for again.
              setAsked(undefined);
              if (!row.name.trim()) setNaming(new Set([...naming].filter((role) => role !== row.role)));
            }}
          />
        ))}
      </ul>
    </fieldset>
  );
}

/** What the server says of a role: what it is for, without the name it opens with, and why the agency can't start without it. */
function about(defaults: SetupDefaults, key: string): { purpose: string; notRetired: string | null } {
  const role = defaults.roles.find((r) => r.role === key);
  if (!role) return { purpose: '', notRetired: null };
  const opening = `${role.name}: `;
  const purpose = role.description.startsWith(opening) ? role.description.slice(opening.length) : role.description;
  return { purpose: purpose.charAt(0).toUpperCase() + purpose.slice(1), notRetired: role.notRetired };
}

function RoleLine({
  index,
  control,
  purpose,
  notRetired,
  isNamed,
  focus,
  onName,
  onTicked,
}: {
  index: number;
  control: Control<SetupValues>;
  purpose: string;
  notRetired: string | null;
  isNamed: boolean;
  /** Its name was just asked for: it is typed next. */
  focus: boolean;
  onName: () => void;
  /** It was ticked or unticked. */
  onTicked: () => void;
}) {
  const row = useWatch({ control, name: `agencyRoles.${index}` as const });
  const retired = useController({ control, name: `agencyRoles.${index}.retired` as const });
  const { standardName } = row;
  // Unticked before the server said so (the defaults are read again in the background): it must be possible to tick it.
  const isFixed = notRetired !== null && !row.retired;
  return (
    <li className={styles.roleRow} data-left-out={row.retired || undefined}>
      <div className={styles.roleHead}>
        <CheckboxField
          id={fieldId(formId, `agencyRoles.${index}.retired`)}
          label={standardName}
          help={
            notRetired ? (
              <>
                {purpose} <span className={styles.line}>{notRetired}</span>
              </>
            ) : (
              purpose
            )
          }
          {...(isFixed && { className: styles.fixed })}
          isReadOnly={isFixed}
          isSelected={!row.retired}
          onChange={(selected) => {
            retired.field.onChange(!selected);
            onTicked();
          }}
          onBlur={retired.field.onBlur}
          {...(retired.fieldState.error?.message && { error: retired.fieldState.error.message })}
        />
        {isFixed && (
          // What the grey box says; why is in its help, which a screen reader reads with the box.
          <span className={styles.always} aria-hidden="true">
            Always
          </span>
        )}
        {!row.retired && !isNamed && (
          <Button variant="quiet" className={styles.rename} onPress={onName}>
            Rename<span className="sr-only"> {standardName}</span>
          </Button>
        )}
      </div>
      {!row.retired && isNamed && (
        <FormTextField
          formId={formId}
          name={`agencyRoles.${index}.name`}
          control={control}
          label={roleNameLabel(row)}
          placeholder={standardName}
          maxLength={roleNameLimits.max}
          // Asked for by pressing Rename: the name is typed next.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus={focus}
        />
      )}
    </li>
  );
}

const addId = `${formId}-add-unit`;
const removeId = (index: number) => `${fieldId(formId, `units.${index}`)}-remove`;
const rowId = (index: number) => `${fieldId(formId, `units.${index}`)}-row`;

export function UnitsStep({
  defaults,
  control,
  onRemoved,
}: StepProps & {
  /** A row was removed: what was wrong with another may no longer be. */
  onRemoved: () => void;
}) {
  const { fields, append, remove, replace } = useFieldArray({ control, name: 'units' });
  const units = useWatch({ control, name: 'units' });
  const count = givenUnits(units).length;
  // Where the focus goes once the rows have changed: a row just added, or what stands where a pressed button was.
  const focusNext = useRef<string>(undefined);
  useEffect(() => {
    if (focusNext.current) document.getElementById(focusNext.current)?.focus();
    focusNext.current = undefined;
  }, [fields]);

  const nameId = (index: number) => fieldId(formId, `units.${index}.name`);
  const add = () => {
    focusNext.current = nameId(fields.length);
    append(blankUnit, { shouldFocus: false });
  };
  /** Enter in a unit goes to the next one, a new one after the last; in an empty row it is the form's Next, as in any field. */
  const onEnter = (index: number) => {
    if (!units[index]?.name.trim()) return false;
    if (index + 1 < fields.length) document.getElementById(nameId(index + 1))?.focus();
    else if (fields.length < maxUnits) add();
    else return false;
    return true;
  };
  return (
    <div className={styles.fields}>
      <p className={styles.muted}>
        The bureaus, squads or details its people and cases are assigned to. An agency needs none to start: the Units
        page adds them at any time, and puts one inside another.
      </p>
      {fields.length > 0 && (
        <ol className={styles.unitRows} aria-label="Units">
          {fields.map((field, i) => (
            // By its place too: a React Aria button keeps the id it was made with, and the focus goes to it by its id.
            <li key={`${field.id} ${i}`} className={styles.unitRow} aria-label={unitLabel(i)}>
              {/* Each box is named by its label and its row ("Name, Unit 2"): the labels alone are the same in every row. */}
              <span id={rowId(i)} hidden>
                {unitLabel(i)}
              </span>
              {(['name', 'code'] as const).map((part) => (
                <FormTextField
                  key={part}
                  formId={formId}
                  name={`units.${i}.${part}`}
                  control={control}
                  label={part === 'name' ? 'Name' : 'Code'}
                  aria-labelledby={rowId(i)}
                  isRequired={part === 'name'}
                  maxLength={part === 'name' ? limits.unitName : limits.unitCode}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' && onEnter(i)) e.preventDefault();
                    else e.continuePropagation();
                  }}
                />
              ))}
              <Button
                id={removeId(i)}
                variant="quiet"
                className={styles.removeUnit}
                aria-label={`Remove ${units[i]?.name.trim() || unitLabel(i).toLowerCase()}`}
                onPress={() => {
                  focusNext.current = fields.length === 1 ? addId : removeId(Math.min(i, fields.length - 2));
                  remove(i);
                  onRemoved();
                }}
              >
                <Trash2 aria-hidden="true" />
              </Button>
            </li>
          ))}
        </ol>
      )}
      <div className={styles.actions}>
        {fields.length < maxUnits && (
          <Button id={addId} variant="secondary" onPress={add}>
            <Plus aria-hidden="true" />
            Add a unit
          </Button>
        )}
        {count === 0 && defaults.defaultUnits.length > 0 && (
          <Button
            variant="secondary"
            onPress={() => {
              focusNext.current = addId;
              replace(defaults.defaultUnits.map(({ name, code }) => ({ name, code: code ?? '' })));
            }}
          >
            Start with the usual investigative units
          </Button>
        )}
        {/* Always there, so that a screen reader hears it change: the six rows of the usual units, a row removed. */}
        <p role="status" className={styles.muted}>
          {fields.length >= maxUnits
            ? `Setup adds at most ${maxUnits} units. Add the others on the Units page.`
            : count > 0
              ? count === 1
                ? '1 unit'
                : `${count} units`
              : ''}
        </p>
      </div>
    </div>
  );
}
