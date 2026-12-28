// A unit's dialog: a new unit, a unit's details (name, kind, type label, code), or its place in the structure (a move).
// A change sends every field and the version the list returned (`expectedVersion`), so a unit changed meanwhile is
// refused, not overwritten. A move, or a change of kind, is refused to anyone assigned to the unit or a unit beneath it,
// or whose own reach the move would widen (1.3 PR 3, D27): the server words that refusal and the dialog shows it as it
// comes. The server is the authority on every rule (names unique among siblings, codes unique, no unit under itself or
// under an inactive one, the depth of the structure).
import { useRef, useState, type FormEvent } from 'react';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { createUnit, updateUnit, type OrgUnit } from './api';
import { notConfirmed, useConfirmedChange } from './ConfirmRestrictedAccessDialog';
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
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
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
  onStarted,
  onRefused,
}: {
  mode: UnitDialogMode;
  units: readonly OrgUnit[];
  onCancel: () => void;
  /** After a save: the unit's id and the name it now has. */
  onSaved: (id: string, name: string) => Promise<void> | void;
  /** A save is under way. */
  onStarted?: () => void;
  /**
   * After a refusal other than a field's: the list is read again, and when the unit changed meanwhile the dialog offers
   * its newest version to start again from.
   */
  onRefused?: () => void;
}) {
  // The version the form began from: every save sends it, so a unit changed meanwhile is refused until the user takes the
  // newest version (the list, read again after a refusal, holds it), never overwritten with what they typed.
  const [base, setBase] = useState(mode.kind === 'create' ? undefined : mode.unit);
  const latest = base && (units.find((u) => u.id === base.id) ?? base);
  const stale = base !== undefined && latest !== undefined && latest.version !== base.version;
  const [values, setValues] = useState<UnitValues>(() =>
    unitValues(base, mode.kind === 'create' ? (mode.parentId ?? TOP) : undefined),
  );
  const [errors, setErrors] = useState<FieldErrors<keyof UnitValues>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const confirmed = useConfirmedChange();
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  const set = (field: keyof UnitValues) => (value: string) => setValues((v) => ({ ...v, [field]: value }));

  const showNewest = () => {
    if (!latest) return;
    setBase(latest);
    setValues(unitValues(latest));
    setErrors({});
    setProblem(undefined);
    // The button goes with the notice: the first field takes the focus, to start again.
    formRef.current?.querySelector<HTMLElement>('input, button:not([data-info-tip])')?.focus();
  };

  // Only the fields this dialog shows: a refusal naming another goes to the messages under them, never nowhere.
  const shownFields = Object.fromEntries(
    Object.entries(serverFields).filter(([, f]) => (f === 'parent' ? mode.kind !== 'details' : mode.kind !== 'move')),
  ) as Record<string, keyof UnitValues>;
  const server = serverErrors(problem, shownFields);
  const fieldError = (field: keyof UnitValues) => errors[field] ?? server?.fields[field];

  const choices = parentChoices(units, latest);
  const parentOptions = [
    { id: TOP, label: 'The top of the structure' },
    ...choices.map((u) => ({ id: u.id, label: `${unitPath(units, u.id)}${u.isActive ? '' : ' (inactive)'}` })),
  ];

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkUnit(values);
    if (mode.kind === 'move' && base && values.parent === (base.parentId ?? TOP))
      found.parent = 'Choose a place other than where it is now.';
    setErrors(found);
    if (Object.keys(found).length) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    onStarted?.();
    try {
      if (base) {
        // A move under a unit a module is limited to opens it to the unit's people (R10).
        const saved = await confirmed.run((confirmRestrictedAccess) =>
          updateUnit(base.id, { ...toUpdateUnit(values, base), confirmRestrictedAccess }),
        );
        if (saved === notConfirmed) return;
        await onSaved(base.id, values.name.trim());
      } else {
        const { id } = await createUnit(toCreateUnit(values));
        await onSaved(id, values.name.trim());
      }
    } catch (err) {
      setProblem(err);
      const server = serverErrors(err, shownFields);
      if (!server) onRefused?.();
      else if (Object.keys(server.fields).length) focusFirstInvalid();
    } finally {
      setBusy(false);
    }
  };

  const title =
    !base ? 'New unit' : mode.kind === 'move' ? `Move "${base.name}"` : `Change "${base.name}"`;
  const other = problem !== undefined && !server ? problem : undefined;
  const showDetails = mode.kind !== 'move';
  const showParent = mode.kind !== 'details';

  return (
    <FormDialog isOpen title={title} onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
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
              help="A division groups the units beneath it: division scope covers it and everything under it."
              options={kindOptions}
              selectedKey={values.kind}
              onSelectionChange={set('kind')}
              error={fieldError('kind')}
            />
            <TextField
              label="Type label"
              description="Optional."
              help="The agency's own word for it, such as bureau, section or squad."
              value={values.typeLabel}
              onChange={set('typeLabel')}
              maxLength={limits.typeLabel}
              error={fieldError('typeLabel')}
            />
            <TextField
              label="Code"
              description="Optional."
              help="A short code, unique in the agency."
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
                ? base?.parentId
                  ? `Now under ${unitPath(units, base.parentId)}.`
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
        {stale && (
          <StatusMessage
            kind="warning"
            title="Someone else changed this unit meanwhile"
            actions={<Button onPress={showNewest}>Show the newest version</Button>}
          >
            <p>Saving what is on screen is refused. Show the newest version, then make your change again.</p>
          </StatusMessage>
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            {mode.kind === 'move' ? 'Move' : 'Save'}
          </Button>
        </div>
      </form>
      {confirmed.dialog}
    </FormDialog>
  );
}
