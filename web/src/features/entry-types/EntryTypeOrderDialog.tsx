// The order of an agency's "What happened?" list (roadmap 4.13, entry by type, E2). An officer sees the list in its two groups, so a
// type moves among the types of its group; which group it is in is the type's own form's. Moved by buttons, which a keyboard reaches,
// and saved once as a whole with the order the list had at the first move (`orderEdition`): refused because the list changed
// meanwhile, the order made here stays, laid over the list as it is now, and can be saved again.
import { useRef, useState, type FormEvent } from 'react';
import { ArrowDown, ArrowUp } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { setEntryTypeOrder, type EntryType } from './api';
import { groups, stepped } from './entryTypes';
import styles from './entryTypes.module.css';

export interface EntryTypeOrderDialogProps {
  types: EntryType[];
  /** The order the list was read in, sent back with the new one. The one shown at the first move counts, not a later read's. */
  orderEdition: string;
  onCancel: () => void;
  /** Refused: a type was added or the order changed meanwhile, so the list is read again. Answers the order it has now. */
  onChangedMeanwhile: () => Promise<string | undefined>;
  onSaved: () => Promise<void>;
}

/** The types as an officer sees them: each group's in the agency's order, one group after the other. */
export function inGroups(types: readonly EntryType[]): EntryType[] {
  const known: readonly string[] = groups.map((g) => g.id);
  return [
    ...groups.flatMap((g) => types.filter((t) => t.group === g.id)),
    ...types.filter((t) => !known.includes(t.group)),
  ];
}

export function EntryTypeOrderDialog({
  types,
  orderEdition,
  onCancel,
  onChangedMeanwhile,
  onSaved,
}: EntryTypeOrderDialogProps) {
  // The list is read again by itself (a return to the window), and the dialog shows it. The edition stays the one the order was made
  // over until a refusal has said that the list changed: else the save would write over somebody's order unseen.
  const [edition, setEdition] = useState<string>();
  const [moved, setMoved] = useState<string[]>();
  const [said, setSaid] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const lists = useRef<HTMLDivElement>(null);

  const standing = inGroups(types).map((t) => t.id);
  // One added since the types were moved comes last in its group, and the groups are those the types are in now.
  const order = moved
    ? [...moved.filter((id) => standing.includes(id)), ...standing.filter((id) => !moved.includes(id))]
    : standing;
  const ids = inGroups(order.flatMap((id) => types.filter((t) => t.id === id))).map((t) => t.id);
  const isChanged = ids.some((id, at) => id !== standing[at]);
  const typeOf = (id: string) => types.find((t) => t.id === id);

  const move = (id: string, by: -1 | 1) => {
    const type = typeOf(id);
    if (!type) return;
    const ofGroup = ids.filter((x) => typeOf(x)?.group === type.group);
    // The whole list is the groups one after the other, so a step inside a group is a step in the whole list.
    const next = stepped(ids, id, by);
    const at = stepped(ofGroup, id, by).indexOf(id);
    if (!moved) setEdition(orderEdition);
    setMoved(next);
    setSaid(`${type.name} is now ${at + 1} of ${ofGroup.length}.`);
    // At either end the button just pressed is turned off: the keyboard stays with the type, on its other button.
    if (at === 0 || at === ofGroup.length - 1)
      focusWhenPresent(() =>
        lists.current?.querySelector<HTMLElement>(`[data-move="${id} ${by === 1 ? 'up' : 'down'}"]:not(:disabled)`),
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
      await setEntryTypeOrder(ids, edition ?? orderEdition);
      await onSaved();
    } catch (err) {
      const now = await onChangedMeanwhile();
      if (err instanceof ApiProblem && err.code === ProblemCodes.concurrency && now !== undefined) setEdition(now);
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };

  const shown = groups
    .map((g) => ({ ...g, ids: ids.filter((id) => typeOf(id)?.group === g.id) }))
    .filter((g) => g.ids.length > 0);

  return (
    <FormDialog isOpen title="Order of the types" onCancel={() => !busy && onCancel()}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>
          The order an officer sees them in, group by group. A type that is switched off keeps its place.
        </p>
        <div ref={lists} className={styles.dialogForm}>
          {shown.map((g) => (
            <section key={g.id} className={styles.orderGroup} aria-label={g.label}>
              <h3>{g.label}</h3>
              <ol className={styles.order}>
                {g.ids.map((id, at) => {
                  const type = typeOf(id);
                  const name = type?.name ?? '';
                  return (
                    <li key={id} className={styles.rank}>
                      <span className={styles.place}>{at + 1}</span>
                      <span className={styles.rankName}>
                        {name}
                        {type && !type.isActive && <span>Off</span>}
                      </span>
                      <Button
                        aria-label={`Move ${name} up`}
                        data-move={`${id} up`}
                        onPress={() => move(id, -1)}
                        isDisabled={at === 0 || busy}
                      >
                        <ArrowUp aria-hidden="true" />
                      </Button>
                      <Button
                        aria-label={`Move ${name} down`}
                        data-move={`${id} down`}
                        onPress={() => move(id, 1)}
                        isDisabled={at === g.ids.length - 1 || busy}
                      >
                        <ArrowDown aria-hidden="true" />
                      </Button>
                    </li>
                  );
                })}
              </ol>
            </section>
          ))}
        </div>
        <p role="status" className="sr-only">
          {said}
        </p>
        {problem instanceof ApiProblem && problem.code === ProblemCodes.concurrency ? (
          <StatusMessage kind="error" title="Not saved: somebody changed the list while you were ordering it">
            Your order is still here, over the list as it is now. Check it, then save again.
          </StatusMessage>
        ) : (
          problem !== undefined && <ProblemMessage error={problem} action="Could not save the order" />
        )}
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
