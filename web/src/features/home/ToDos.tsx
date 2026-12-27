// "To-dos" on home (roadmap 4.4): lines the reader types for themselves. One tap ticks a line off; it stays, struck through, until
// the page is left, so a wrong tap is put right with another. The box says who sees them and that they are part of no record.
import { useRef, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { InfoTip } from '../../components/InfoTip';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { useAnnouncement } from '../arrests/useAnnouncement';
import { addToDo, tickToDo, toDoMaxLength, toDosQuery, type ToDo } from './toDosApi';
import home from './home.module.css';
import styles from './homeLists.module.css';

/** How many show before "Show all": the box stays small. */
const shown = 5;

/** One press on a line's box: ticked off, or the tick taken back. */
interface Press {
  item: ToDo;
  isDone: boolean;
}

const latestFirst = (a: ToDo, b: ToDo) => b.createdAtUtc.localeCompare(a.createdAtUtc);

export function ToDos() {
  const queryClient = useQueryClient();
  const list = useQuery(toDosQuery);
  const [text, setText] = useState('');
  useReportUnsaved(text.trim() !== '');
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const [all, setAll] = useState(false);
  /**
   * The last press on each line since the page was opened, which counts over the server's list: a ticked line has left that list,
   * and one whose tick is taken back is not on it again until the server has answered.
   */
  const lastPress = useRef(new Map<string, Press>());
  const [pressed, setPressed] = useState<readonly Press[]>([]);
  // Of several quick presses any can be refused: kept here, for a mutation knows only its last one. The next press is a new try.
  const [refusal, setRefusal] = useState<unknown>();
  const [announcement, say] = useAnnouncement();

  /** Changes the list this page holds, or asks for it where it could not be read; an answer that set out before the change is not waited for. */
  const change = async (to: (items: ToDo[]) => ToDo[]) => {
    await queryClient.cancelQueries({ queryKey: toDosQuery.queryKey });
    if (!queryClient.getQueryData(toDosQuery.queryKey))
      return queryClient.invalidateQueries({ queryKey: toDosQuery.queryKey });
    queryClient.setQueryData(toDosQuery.queryKey, (data) => data && { ...data, items: to(data.items) });
  };
  const without = (item: ToDo) => (items: readonly ToDo[]) => items.filter((i) => i.id !== item.id);
  const hold = (press: Press) => {
    lastPress.current.set(press.item.id, press);
    setPressed([...lastPress.current.values()]);
  };

  const add = useMutation({
    mutationFn: addToDo,
    onSuccess: async (added, sent) => {
      // What was typed while this one was on its way stays.
      setText((now) => (now.trim() === sent ? '' : now));
      say('Added.');
      await change((items) => [added, ...without(added)(items)]);
    },
  });
  const tick = useMutation({
    // One after another, so that a tick and its undo reach the server in the order of the taps.
    scope: { id: 'to-dos' },
    mutationFn: ({ item, isDone }: Press) => tickToDo(item.id, isDone),
    // An answer to an earlier press than the last changes nothing here: the last one's is on its way.
    onSuccess: (_, press) => {
      if (lastPress.current.get(press.item.id) !== press) return;
      return change((items) =>
        press.isDone ? without(press.item)(items) : [press.item, ...without(press.item)(items)],
      );
    },
    onError: (error, press) => {
      if (lastPress.current.get(press.item.id) === press) {
        setRefusal(error);
        hold({ ...press, isDone: !press.isDone });
      }
      return queryClient.invalidateQueries({ queryKey: toDosQuery.queryKey });
    },
  });

  if ((!list.data && !list.error) || list.data?.offered === false) return null;
  const isDone = (item: ToDo) => pressed.some((p) => p.isDone && p.item.id === item.id);
  const items = [
    ...(list.data?.items ?? []).filter((item) => !pressed.some((p) => p.item.id === item.id)),
    ...pressed.map((p) => p.item),
  ].sort(latestFirst);
  const open = items.filter((item) => !isDone(item)).length;

  const onAdd = (event: FormEvent) => {
    event.preventDefault();
    const typed = text.trim();
    if (!typed || add.isPending) return;
    // The button has nothing to add from here on, and would drop the keyboard: it goes back to the field, for the next line.
    field.current?.focus();
    add.mutate(typed);
  };
  const onTick = (item: ToDo, selected: boolean) => {
    const press = { item, isDone: selected };
    hold(press);
    setRefusal(undefined);
    tick.mutate(press);
  };

  return (
    <section className={styles.list} aria-labelledby="home-to-dos-title">
      <div className={styles.head}>
        <h2 id="home-to-dos-title" className={styles.title}>
          To-dos
        </h2>
        {open > 0 && <span className={home.badge}>{open}</span>}
        <InfoTip label="To-dos">
          <p className={styles.help}>
            Reminders for yourself. Put names and the facts of a case in the report, not here.
          </p>
          <p className={styles.help}>
            One you tick off is deleted within about a day
            {list.data && `, an open one after ${list.data.keptDays} days`}. Until then a court or a records request may
            still ask your agency for it.
          </p>
        </InfoTip>
        <p className={styles.note}>Only you see these. Not part of any record.</p>
      </div>
      {list.error && <ProblemMessage error={list.error} action="Could not load your to-dos" />}
      {add.error && <ProblemMessage error={add.error} action="Could not add the to-do" />}
      {refusal !== undefined && <ProblemMessage error={refusal} action="Could not change the to-do" />}
      <form className={styles.add} onSubmit={onAdd}>
        <TextField
          label="Add a to-do"
          inputRef={field}
          className={styles.addField ?? ''}
          placeholder="Add a to-do"
          value={text}
          onChange={setText}
          maxLength={toDoMaxLength}
          enterKeyHint="done"
        />
        <Button type="submit" isDisabled={!text.trim() || add.isPending}>
          Add
        </Button>
      </form>
      {items.length > 0 && (
        <ul className={styles.rows}>
          {(all ? items : items.slice(0, shown)).map((item) => (
            <li key={item.id} className={styles.row}>
              <CheckboxField
                label={item.text}
                isSelected={isDone(item)}
                onChange={(selected) => onTick(item, selected)}
                className={styles.toDo ?? ''}
              />
            </li>
          ))}
        </ul>
      )}
      {items.length > shown && (
        <Button variant="quiet" className={styles.more ?? ''} onPress={() => setAll(!all)}>
          {all ? 'Show fewer' : `Show all ${items.length}`}
        </Button>
      )}
      <span role="status" className="sr-only">
        {announcement}
      </span>
    </section>
  );
}
