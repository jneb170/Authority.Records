// Giving one role, or everyone, a value of a setting that may be set by role (roadmap 3.11 PR 11, D22), or taking it away. The
// lock is always sent: the server refuses a request that leaves it out, so nobody lifts one by accident.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { refreshRoleSettings, resetValueByRole, setValueByRole, type SettingByRole } from './api';
import styles from './roleSettings.module.css';

/** Whose value is changed, and what they have now: a role by its key, or everyone in the agency (null). */
export interface ValueFor {
  role: string | null;
  name: string;
  value: string | null;
  locked: boolean;
}

/** The option for no value; no value of a setting is spelt so. */
const none = '-';

/** A value as people read it. */
export const choiceLabel = (setting: SettingByRole, value: string | null) =>
  setting.choices.find((c) => c.code === value)?.label ?? value ?? 'none';

export function ValueByRoleDialog({
  setting,
  target,
  onClose,
  onSaved,
}: {
  setting: SettingByRole;
  target: ValueFor;
  onClose: () => void;
  onSaved: (notice: string) => void;
}) {
  const queryClient = useQueryClient();
  const [value, setValue] = useState(target.value ?? none);
  const [locked, setLocked] = useState(target.locked);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const form = useRef<HTMLFormElement>(null);
  const forEveryone = target.role === null;

  const firstField = () => form.current?.querySelector<HTMLElement>('button:not([data-info-tip])');
  useEffect(() => firstField()?.focus(), []);

  const refusal =
    problem instanceof ApiProblem && problem.code === ProblemCodes.validation
      ? Object.values(problem.problem.errors ?? {})[0]?.[0]
      : undefined;

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const lock = value !== none && locked;
    if (value === (target.value ?? none) && lock === target.locked) {
      onClose();
      return;
    }
    setProblem(undefined);
    setBusy(true);
    try {
      if (value === none) await resetValueByRole(target.role, setting.key);
      else await setValueByRole(target.role, setting.key, value, lock);
      await refreshRoleSettings(queryClient);
      const who = forEveryone ? 'everyone' : target.name;
      onSaved(
        value === none
          ? `${setting.title}: ${forEveryone ? 'everyone has the standard one again' : `${who} has the same as everyone again`}.`
          : `${setting.title} for ${who}: ${choiceLabel(setting, value)}${lock ? ', locked' : ''}.`,
      );
    } catch (err) {
      setProblem(err);
      firstField()?.focus();
      // What the page shows may be why: a lock placed on the value for everyone since it was read.
      void refreshRoleSettings(queryClient);
    } finally {
      setBusy(false);
    }
  };

  return (
    // A save under way cannot be called off, so the dialog stays until it is known how it ended.
    <FormDialog isOpen title={`${setting.title} for ${target.name}`} onCancel={() => !busy && onClose()}>
      <form ref={form} onSubmit={(e) => void save(e)} noValidate className={styles.dialogForm}>
        <SelectField
          label="Value"
          options={[
            { id: none, label: forEveryone ? 'The standard one' : 'The same as everyone' },
            ...setting.choices.map((c) => ({ id: c.code, label: c.label })),
          ]}
          selectedKey={value}
          onSelectionChange={setValue}
          {...(refusal ? { error: refusal } : {})}
        />
        {setting.mayLock && (
          <CheckboxField
            label={forEveryone ? 'The same for everyone' : 'Its people can’t choose their own'}
            description={
              value === none
                ? 'Choose a value to lock it.'
                : forEveryone
                  ? 'Nobody who can open it has another. What a role was given, or somebody chose, is kept and comes back when this is lifted.'
                  : 'Somebody with several roles is held to it only where this is the highest of them. What they chose is kept and comes back when this is lifted.'
            }
            isSelected={value !== none && locked}
            isDisabled={value === none}
            onChange={setLocked}
          />
        )}
        {problem !== undefined && !refusal && <ProblemMessage error={problem} action="Could not save the value" />}
        <div className={styles.dialogActions}>
          <Button onPress={onClose} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isPending={busy}>
            Save
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
