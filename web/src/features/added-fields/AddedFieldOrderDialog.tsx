// The order an agency's own fields show in on a report (roadmap 4.11, D2). Moved by buttons, which a keyboard reaches, and saved once
// as a whole, since each save is a line of the audit trail.
import { useRef, useState, type FormEvent } from 'react';
import { ArrowDown, ArrowUp } from 'lucide-react';
import { Button } from '../../components/Button';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { stepped } from './addedFields';
import { setAddedFieldOrder, type AddedField } from './api';
import styles from './addedFields.module.css';

export interface AddedFieldOrderDialogProps {
  fields: AddedField[];
  onCancel: () => void;
  /** Refused: a field was added or deleted meanwhile, so the list is read again. */
  onChangedMeanwhile: () => Promise<unknown>;
  onSaved: () => Promise<void>;
}

export function AddedFieldOrderDialog({ fields, onCancel, onChangedMeanwhile, onSaved }: AddedFieldOrderDialogProps) {
  const [moved, setMoved] = useState<string[]>();
  const [said, setSaid] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const list = useRef<HTMLOListElement>(null);

  // One added since the fields were moved comes last, and one deleted is left out.
  const standing = fields.map((f) => f.id);
  const ids = moved
    ? [...moved.filter((id) => standing.includes(id)), ...standing.filter((id) => !moved.includes(id))]
    : standing;
  const isChanged = ids.some((id, at) => id !== standing[at]);
  const nameOf = (id: string) => fields.find((f) => f.id === id)?.name ?? '';

  const move = (id: string, by: -1 | 1) => {
    const next = stepped(ids, id, by);
    const at = next.indexOf(id);
    setMoved(next);
    setSaid(`${nameOf(id)} is now ${at + 1} of ${next.length}.`);
    // At either end the button just pressed is turned off: the keyboard stays with the field, on its other button.
    if (at === 0 || at === next.length - 1)
      focusWhenPresent(() =>
        list.current?.querySelector<HTMLElement>(`[data-move="${id} ${by === 1 ? 'up' : 'down'}"]:not(:disabled)`),
      );
  };

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    if (!isChanged) {
      onCancel();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      await setAddedFieldOrder(ids);
      await onSaved();
    } catch (err) {
      setProblem(err);
      await onChangedMeanwhile();
    } finally {
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title="Order of the fields" onCancel={() => !busy && onCancel()}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>The order they show in on a report. A field that is switched off keeps its place.</p>
        <ol ref={list} className={styles.order}>
          {ids.map((id, at) => (
            <li key={id} className={styles.rank}>
              <span className={styles.place}>{at + 1}</span>
              <span className={styles.rankName}>{nameOf(id)}</span>
              <Button
                aria-label={`Move ${nameOf(id)} up`}
                data-move={`${id} up`}
                onPress={() => move(id, -1)}
                isDisabled={at === 0 || busy}
              >
                <ArrowUp aria-hidden="true" />
              </Button>
              <Button
                aria-label={`Move ${nameOf(id)} down`}
                data-move={`${id} down`}
                onPress={() => move(id, 1)}
                isDisabled={at === ids.length - 1 || busy}
              >
                <ArrowDown aria-hidden="true" />
              </Button>
            </li>
          ))}
        </ol>
        <p role="status" className="sr-only">
          {said}
        </p>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not save the order" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isPending={busy}>
            Save the order
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
