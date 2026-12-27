// "To-dos" on home (roadmap 4.4): lines the reader types for themselves. One tap ticks a line off; it stays, struck through, until
// the page is left, so a wrong tap is put right with another. The box says who sees them and that they are part of no record.
import { useRef, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { InfoTip } from '../../components/InfoTip';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useAnnouncement } from '../arrests/useAnnouncement';
import { addToDo, tickToDo, toDoMaxLength, toDosQuery, type ToDo } from './toDosApi';
import home from './home.module.css';
import styles from './homeLists.module.css';

/** How many show before "Show all": the box stays small. */
const shown = 5;

const latestFirst = (a: ToDo, b: ToDo) => b.createdAtUtc.localeCompare(a.createdAtUtc);

export function ToDos() {
  const queryClient = useQueryClient();
  const list = useQuery(toDosQuery);
  const [text, setText] = useState('');
  const [all, setAll] = useState(false);
  /** Ticked off since the page was opened: no longer on the server's list, still on this one. */
  const [done, setDone] = useState<readonly ToDo[]>([]);
  /** The same, for an answer that comes after the next tap. */
  const doneNow = useRef(new Set<string>());
  const [announcement, say] = useAnnouncement();

  /** Changes the list this page holds; an answer that set out before the change is not waited for. */
  const change = async (to: (items: ToDo[]) => ToDo[]) => {
    await queryClient.cancelQueries({ queryKey: toDosQuery.queryKey });
    queryClient.setQueryData(toDosQuery.queryKey, (data) => data && { ...data, items: to(data.items) });
  };
  const without = (item: ToDo) => (items: readonly ToDo[]) => items.filter((i) => i.id !== item.id);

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
    mutationFn: ({ item, isDone }: { item: ToDo; isDone: boolean }) => tickToDo(item.id, isDone),
    onSuccess: (_, { item }) => change((items) => (doneNow.current.has(item.id) ? without(item)(items) : items)),
    onError: (_, { item, isDone }) => {
      if (isDone) doneNow.current.delete(item.id);
      setDone((now) => (isDone ? without(item)(now) : now));
      return queryClient.invalidateQueries({ queryKey: toDosQuery.queryKey });
    },
  });

  if ((!list.data && !list.error) || list.data?.offered === false) return null;
  const isDone = (item: ToDo) => done.some((d) => d.id === item.id);
  const open = (list.data?.items ?? []).filter((item) => !isDone(item));
  const items = [...open, ...done].sort(latestFirst);

  const onAdd = (event: FormEvent) => {
    event.preventDefault();
    const typed = text.trim();
    if (typed && !add.isPending) add.mutate(typed);
  };
  const onTick = (item: ToDo, selected: boolean) => {
    if (selected) doneNow.current.add(item.id);
    else doneNow.current.delete(item.id);
    setDone((now) => (selected ? [...without(item)(now), item] : without(item)(now)));
    // Until the server has it back, the line is held here.
    if (!selected) void change((held) => [item, ...without(item)(held)]);
    tick.mutate({ item, isDone: selected });
  };

  return (
    <section className={styles.list} aria-labelledby="home-to-dos-title">
      <div className={styles.head}>
        <h2 id="home-to-dos-title" className={styles.title}>
          To-dos
        </h2>
        {open.length > 0 && <span className={home.badge}>{open.length}</span>}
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
      {tick.error && <ProblemMessage error={tick.error} action="Could not change the to-do" />}
      <form className={styles.add} onSubmit={onAdd}>
        <TextField
          label="Add a to-do"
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
