// The one question a new connection starts from (Flow A's "Name it"), and the same box to rename one: a plain name the
// agency's people know it by. The server checks it (CreateInterfaceConnectionValidator) and words every refusal; the box
// checks only that something is typed.
import { useState, type FormEvent, type ReactNode } from 'react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import styles from './interfaces.module.css';

/** InterfaceConnection.NameMaxLength. */
const nameMaxLength = 100;

/** The validator's message for the name, when the refusal is about it alone. */
function nameError(problem: unknown): string | undefined {
  if (!(problem instanceof ApiProblem) || problem.code !== ProblemCodes.validation) return undefined;
  const entries = Object.entries(problem.problem.errors ?? {});
  return entries.length > 0 && entries.every(([key]) => key.toLowerCase() === 'name')
    ? entries.flatMap(([, messages]) => messages).join(' ')
    : undefined;
}

export function ConnectionNameDialog({
  title,
  initialName,
  submitLabel,
  action,
  onSubmit,
  onCancel,
  children,
}: {
  title: string;
  initialName: string;
  submitLabel: string;
  /** What could not be done, for the refusal: "Could not rename the connection". */
  action: string;
  /** Sends the name and leaves the dialog; a refusal is shown here with the name kept. */
  onSubmit: (name: string) => Promise<void>;
  onCancel: () => void;
  children?: ReactNode;
}) {
  const [name, setName] = useState(initialName);
  const [missing, setMissing] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const refused = nameError(problem);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setProblem(undefined);
    setMissing(!name.trim());
    if (!name.trim()) return;
    setBusy(true);
    try {
      await onSubmit(name.trim());
    } catch (err) {
      setProblem(err);
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title={title} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {children}
        {problem !== undefined && !refused && <ProblemMessage error={problem} action={action} />}
        <TextField
          label="Name"
          isRequired
          // The dialog's one field: opening it is asking for the name.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          help="What your agency’s people call it. It is shown on every page about the connection."
          value={name}
          maxLength={nameMaxLength}
          onChange={(value) => {
            setName(value);
            setMissing(false);
          }}
          error={missing ? 'Give the connection a name.' : refused}
        />
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            {submitLabel}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
