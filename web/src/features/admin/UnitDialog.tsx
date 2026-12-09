// A unit's dialog: a new unit, a unit's details (name, kind, type label, code), or its place in the structure (a move).
// A change sends every field and the version the list returned (`expectedVersion`), so a unit changed meanwhile is
// refused, not overwritten. A move, or a change of kind, is refused to anyone assigned to the unit or a unit beneath it,
// or whose own reach the move would widen (1.3 PR 3, D27): the server words that refusal and the dialog shows it as it
// comes. The server is the authority on every rule (names unique among siblings, codes unique, no unit under itself or
// under an inactive one, the depth of the structure).
import { useState, type FormEvent } from 'react';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { createUnit, updateUnit, type OrgUnit } from './api';
import {
  checkUnit,
  limits,
  serverErrors,
  toCreateUnit,
  toUpdateUnit,
  TOP,
  unitValues,
  type FieldErrors,
  type UnitValues,
} from './structureForms';
import { kindName, parentChoices, unitPath, UnitKind } from './unitTree';
import styles from './admin.module.css';

export type UnitDialogMode =
  | { kind: 'create'; parentId?: string | undefined }
  | { kind: 'details'; unit: OrgUnit }
  | { kind: 'move'; unit: OrgUnit };

const kindOptions = [
  { id: String(UnitKind.Unit), label: kindName(UnitKind.Unit) },
  { id: String(UnitKind.Division), label: kindName(UnitKind.Division) },
];

// The validator's property names (and the route's own `kind`) to the dialog's fields.
const serverFields: Record<string, keyof UnitValues> = {
  name: 'name',
  code: 'code',
  kind: 'kind',
  typeLabel: 'typeLabel',
  parentId: 'parent',
};

export function UnitDialog({
  mode,
  units,
  onCancel,
  onSaved,
  onRefused,
}: {
  mode: UnitDialogMode;
  units: readonly OrgUnit[];
  onCancel: () => void;
  /** After a save: the unit's id and the name it now has. */
  onSaved: (id: string, name: string) => Promise<void> | void;
  /** After a refusal other than a field's: the list is read again, so the next try starts from what the unit is now. */
  onRefused?: () => void;
}) {
  const unit = mode.kind === 'create' ? undefined : mode.unit;
  const [values, setValues] = useState<UnitValues>(() =>
    unitValues(unit, mode.kind === 'create' ? (mode.parentId ?? TOP) : undefined),
  );
  const [errors, setErrors] = useState<FieldErrors<keyof UnitValues>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const set = (field: keyof UnitValues) => (value: string) => setValues((v) => ({ ...v, [field]: value }));

  const server = serverErrors(problem, serverFields);
  const fieldError = (field: keyof UnitValues) => errors[field] ?? server?.fields[field];

  const choices = parentChoices(units, unit);
  const parentOptions = [
    { id: TOP, label: 'The top of the structure' },
    ...choices.map((u) => ({ id: u.id, label: `${unitPath(units, u.id)}${u.isActive ? '' : ' (inactive)'}` })),
  ];

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkUnit(values);
    setErrors(found);
    if (Object.keys(found).length) return;
    setBusy(true);
    setProblem(undefined);
    try {
      if (unit) {
        await updateUnit(unit.id, toUpdateUnit(values, unit));
        await onSaved(unit.id, values.name.trim());
      } else {
        const { id } = await createUnit(toCreateUnit(values));
        await onSaved(id, values.name.trim());
      }
    } catch (err) {
      setProblem(err);
      if (!serverErrors(err, serverFields)) onRefused?.();
    } finally {
      setBusy(false);
    }
  };

  const title =
    mode.kind === 'create' ? 'New unit' : mode.kind === 'move' ? `Move "${mode.unit.name}"` : `Change "${mode.unit.name}"`;
  const other = problem !== undefined && !server ? problem : undefined;
  const showDetails = mode.kind !== 'move';
  const showParent = mode.kind !== 'details';

  return (
    <FormDialog isOpen title={title} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {mode.kind === 'move' && (
          <p className={styles.note}>
            The units beneath it move with it. Unit and division scope follow the structure, and so do modules limited to
            units: nobody moves a unit they are assigned to, or one above it, or into their own unit or division.
          </p>
        )}
        {showDetails && (
          <>
            <TextField
              label="Name"
              isRequired
              // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
              // eslint-disable-next-line jsx-a11y/no-autofocus
              autoFocus
              value={values.name}
              onChange={set('name')}
              maxLength={limits.unitName}
              error={fieldError('name')}
            />
            <SelectField
              label="Kind"
              isRequired
              description="A division groups the units beneath it: division scope covers it and everything under it."
              options={kindOptions}
              selectedKey={values.kind}
              onSelectionChange={set('kind')}
              error={fieldError('kind')}
            />
            <TextField
              label="Type label"
              description="The agency's own word for it, such as bureau, section or squad. Optional."
              value={values.typeLabel}
              onChange={set('typeLabel')}
              maxLength={limits.typeLabel}
              error={fieldError('typeLabel')}
            />
            <TextField
              label="Code"
              description="A short code, unique in the agency. Optional."
              mono
              value={values.code}
              onChange={set('code')}
              maxLength={limits.unitCode}
              error={fieldError('code')}
            />
          </>
        )}
        {showParent && (
          <SelectField
            label="Under"
            isRequired
            description={
              mode.kind === 'move'
                ? mode.unit.parentId
                  ? `Now under ${unitPath(units, mode.unit.parentId)}.`
                  : 'Now at the top of the structure.'
                : 'Inactive units cannot take new units beneath them.'
            }
            options={parentOptions}
            selectedKey={values.parent}
            onSelectionChange={set('parent')}
            error={fieldError('parent')}
          />
        )}
        {server && server.other.length > 0 && (
          <StatusMessage kind="error" title="Could not save the unit">
            {server.other.map((m) => (
              <p key={m}>{m}</p>
            ))}
          </StatusMessage>
        )}
        {other !== undefined && <ProblemMessage error={other} action="Could not save the unit" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            {mode.kind === 'move' ? 'Move' : 'Save'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
