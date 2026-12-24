// The user's record lists (roadmap 3.11 PR 9b): the columns each leaves out and the filter it starts with, one line a list and a
// dialog to change it. Only lists they can open are offered, and only columns they are shown. It changes how a list looks and
// starts for them alone: never which records they can find, what an export holds, or what anybody else sees.
import { useRef, useState, type FormEvent } from 'react';
import type { MySettingChange, MySettings } from '../../api/mySettings';
import { useSaveMySettings } from '../../api/useSaveMySettings';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField } from '../../components/fields';
import { focusIfLost } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import dialogStyles from '../../components/dialog.module.css';
import { entryAllowed, navigation } from '../../layout/navigation';
import { hiddenColumns, startingFilter } from '../../lists/listSettings';
import { recordLists, type RecordList, type RecordListId } from '../../lists/recordLists';
import styles from './mySettings.module.css';

interface MyList {
  id: RecordListId;
  /** As the menu names it. */
  name: string;
  list: RecordList;
  /** The columns the person may leave out and is shown. */
  columns: RecordList['columns'];
  hidden: ReadonlySet<string>;
  start: ReturnType<typeof startingFilter>;
}

/** The lists the menu gives the person, in its order, with what they chose for each. */
function listsOf(user: CurrentUser, mine: MySettings): MyList[] {
  return navigation
    .flatMap((section) => section.entries)
    .filter((entry) => entry.recordList && entryAllowed(entry, user.permissions))
    .flatMap((entry) => {
      const list = recordLists.find((l) => l.to === entry.to);
      if (!list) return [];
      const all: RecordList = list;
      return [
        {
          id: list.id,
          name: entry.label,
          list: all,
          columns: all.columns.filter((c) => !c.needs || hasPermission(user, c.needs)),
          hidden: hiddenColumns(mine, list.id),
          start: startingFilter(mine, list.id),
        },
      ];
    });
}

const leftOut = ({ columns, hidden }: MyList) => columns.filter((c) => hidden.has(c.id));

/** Both of a list's settings; null goes back to the standard list. */
const changesTo = (list: RecordList, columns: string | null, filter: string | null): MySettingChange[] => [
  { key: list.columnsKey, value: columns },
  ...(list.filterKey ? [{ key: list.filterKey, value: filter }] : []),
];

export function ListsSection({ mine }: { mine: MySettings }) {
  const user = useCurrentUser();
  const [editing, setEditing] = useState<RecordListId>();
  const [notice, setNotice] = useState('');
  const heading = useRef<HTMLHeadingElement>(null);
  const reset = useSaveMySettings({
    // "Use the standard list" goes with the choices it cleared.
    onSaved: () => focusIfLost(() => heading.current),
  });
  const lists = listsOf(user, mine);
  if (lists.length === 0) return null;
  const edited = lists.find((l) => l.id === editing);

  return (
    <section aria-labelledby="my-lists" className={styles.section}>
      <h2 id="my-lists" ref={heading} tabIndex={-1}>
        Lists
      </h2>
      <p className={styles.note}>
        The columns each list shows you, and the filter it starts with. A list that starts with a filter says so and
        lets you show everything. Exports always have every column.
      </p>
      <ul className={styles.lists}>
        {lists.map((item) => {
          const { id, name, list, start } = item;
          const out = leftOut(item);
          return (
            <li key={id} className={styles.list}>
              <div>
                <span className={styles.listName}>{name}</span>
                <span className={styles.note}>
                  {out.length === 0 ? 'Every column' : `Without ${out.map((c) => c.label).join(', ')}`}
                  {start && `. Starts with: ${start.label}`}
                </span>
              </div>
              <div className={styles.actions}>
                {(out.length > 0 || start) && mine.canSave && (
                  <Button
                    variant="quiet"
                    isPending={reset.isPending && reset.variables[0]?.key === list.columnsKey}
                    onPress={() => {
                      setNotice('');
                      reset.mutate(changesTo(list, null, null), {
                        onSuccess: () => setNotice(`${name} is the standard list again.`),
                      });
                    }}
                  >
                    Use the standard list <span className="sr-only">for {name}</span>
                  </Button>
                )}
                <Button
                  isDisabled={!mine.canSave}
                  onPress={() => {
                    setNotice('');
                    reset.reset();
                    setEditing(id);
                  }}
                >
                  Change <span className="sr-only">the {name} list</span>
                </Button>
              </div>
            </li>
          );
        })}
      </ul>
      <p role="status" className={styles.notice}>
        {notice}
      </p>
      {reset.error && <ProblemMessage error={reset.error} action="Could not go back to the standard list" />}
      {edited && (
        <ListDialog
          key={edited.id}
          item={edited}
          onClose={() => setEditing(undefined)}
          onSaved={() => {
            setEditing(undefined);
            setNotice(`Your ${edited.name} list is saved.`);
          }}
        />
      )}
    </section>
  );
}

function ListDialog({ item, onClose, onSaved }: { item: MyList; onClose: () => void; onSaved: () => void }) {
  const { name, list, columns } = item;
  const standard = list.filters?.[0];
  // As the dialog opened, to save only what is changed in it.
  const [was] = useState({ hidden: item.hidden, filter: item.start?.id ?? standard?.id });
  const [hidden, setHidden] = useState(was.hidden);
  const [filter, setFilter] = useState(was.filter);
  const save = useSaveMySettings();

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (save.isPending) return;
    // In the list's order, and with any left out before that they are no longer shown.
    const valueOf = (out: ReadonlySet<string>) =>
      list.columns
        .filter((c) => out.has(c.id))
        .map((c) => c.id)
        .join(',') || null;
    // The one left as it was is not sent: another device may have changed it since.
    const changes = changesTo(list, valueOf(hidden), filter === standard?.id ? null : (filter ?? null)).filter(
      ({ key, value }) => (key === list.columnsKey ? value !== valueOf(was.hidden) : filter !== was.filter),
    );
    if (changes.length === 0) return onSaved();
    // Heard only while this dialog is open: one cancelled meanwhile must not close the next.
    save.mutate(changes, { onSuccess: onSaved });
  };

  return (
    <FormDialog isOpen title={`Your ${name} list`} onCancel={onClose}>
      <form className={styles.form} onSubmit={submit}>
        <fieldset className={styles.columns}>
          <legend>Columns to show</legend>
          {columns.map((column) => (
            <CheckboxField
              key={column.id}
              label={column.label}
              isSelected={!hidden.has(column.id)}
              onChange={(shown) =>
                setHidden((was) => {
                  const next = new Set(was);
                  if (shown) next.delete(column.id);
                  else next.add(column.id);
                  return next;
                })
              }
            />
          ))}
          <p className={styles.note}>The list&rsquo;s other columns are always shown.</p>
        </fieldset>
        {list.filters && (
          <SelectField
            label="Start with"
            options={list.filters.map(({ id, label }) => ({ id, label }))}
            selectedKey={filter}
            onSelectionChange={setFilter}
            description="Used when you open the list with no filter of its own, from the menu for example."
          />
        )}
        {save.error && <ProblemMessage error={save.error} action="Could not save your list" />}
        <div className={dialogStyles.actions}>
          <Button onPress={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={save.isPending}>
            Save
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
