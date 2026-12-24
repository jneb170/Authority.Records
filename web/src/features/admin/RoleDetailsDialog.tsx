// A role's name and description (roadmap 1.3R PR 6, R4): the key never changes, so nothing that names the role does either.
import { useRef, useState, type FormEvent } from 'react';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { updateRole, type AgencyRole } from './api';
import { descriptionError, isCustom, nameError, roleLimits } from './roleEditor';
import { serverErrors, type FieldErrors } from './structureForms';
import styles from './roles.module.css';

/** The API's property names, on the form's fields. */
export const roleServerFields = { Name: 'name', Description: 'description' } as const;

export function RoleDetailsDialog({
  role,
  onCancel,
  onSaved,
  onRefused,
}: {
  /** The role as last read. */
  role: AgencyRole;
  onCancel: () => void;
  onSaved: (saved: { version: number }) => Promise<void>;
  onRefused: () => void;
}) {
  const [name, setName] = useState(role.displayName);
  const [description, setDescription] = useState(role.description);
  const [errors, setErrors] = useState<FieldErrors<'name' | 'description'>>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const form = useRef<HTMLFormElement>(null);
  const focusInvalid = useFocusFirstInvalid(form);
  const custom = isCustom(role);
  // What the editor has seen, which is what they agree to write over. A change of the role's permissions is none of this form's.
  const [seen, setSeen] = useState({ name: role.displayName, description: role.description });
  const renamed = !busy && (seen.name !== role.displayName || seen.description !== role.description);

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (busy || renamed) return;
    const found = { name: nameError(name, !custom), description: descriptionError(description) };
    setErrors(found);
    setProblem(undefined);
    if (found.name ?? found.description) return focusInvalid();
    setBusy(true);
    try {
      const saved = await updateRole(role.name, {
        name: name.trim() || null,
        description: description.trim() || null,
        expectedVersion: role.version,
      });
      await onSaved(saved);
    } catch (err) {
      const refused = serverErrors(err, roleServerFields);
      if (refused && refused.other.length === 0) {
        setErrors(refused.fields);
        focusInvalid();
      } else setProblem(err);
      onRefused();
    } finally {
      setBusy(false);
    }
  };

  return (
    // A save under way cannot be called off, so the dialog stays until it is known how it ended.
    <FormDialog isOpen title={`Name and description of ${role.displayName}`} onCancel={() => !busy && onCancel()}>
      <form ref={form} onSubmit={(e) => void save(e)} noValidate className={styles.dialogForm}>
        <TextField
          label="Name"
          isRequired={custom}
          {...(custom ? {} : { description: 'Leave it empty for the standard name.' })}
          value={name}
          onChange={setName}
          maxLength={roleLimits.name}
          error={errors.name}
          // The dialog opens to ask for it (the dialog pattern).
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
        />
        <TextField
          label="Description"
          {...(custom ? {} : { description: 'Leave it empty for the standard description.' })}
          multiline
          rows={3}
          value={description}
          onChange={setDescription}
          maxLength={roleLimits.description}
          error={errors.description}
        />
        {renamed && (
          <StatusMessage
            kind="warning"
            title="Somebody else changed these meanwhile"
            actions={
              <Button onPress={() => setSeen({ name: role.displayName, description: role.description })}>Keep what I entered</Button>
            }
          >
            The name is now “{role.displayName}”, and the description {role.description ? `“${role.description}”` : 'is empty'}.
            Cancel to leave them, or keep yours and save.
          </StatusMessage>
        )}
        {problem !== undefined && <ProblemMessage error={problem} action="Could not save the name" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isPending={busy} isDisabled={renamed}>
            Save
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
