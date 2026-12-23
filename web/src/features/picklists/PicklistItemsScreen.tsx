// One picklist's items (classic retirement B5, in place of the classic Picklist Items page): every item, the switched-off
// ones too, with Add item, Change (its label and place; a code never changes, as the records that hold it keep it),
// Switch off and on (items are never deleted; one the server keeps always on is not offered Switch off), whether the record pages require a value, and for a list with an NCIC
// code table, Load NCIC codes (admin.code-tables), and for one that lacks some of its default items (arrest types), a button that adds them. A long list (vehicle makes) gets a filter and shows at most
// maxItemRows rows. For holders of admin.picklists; the route answers "Page not found" to anyone else, and the server
// refuses each request itself. A list the agency's region publishes says so on each item; one it has locked is shown and
// not changed here (roadmap 3.11, D31), but for whether a value is required. The type in the address is matched ignoring case (findList); one that names no picklist
// says so.
import { useEffect, useId, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Pencil, Plus, Power, PowerOff } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { CheckboxField, TextField } from '../../components/fields';
import { focusIfLost, focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import {
  addMissingDefaults,
  addPicklistItem,
  importNcicTable,
  picklistItemsQuery,
  picklistKeys,
  picklistListsQuery,
  picklistRegionQuery,
  picklistSettingQuery,
  setPicklistItemActive,
  setPicklistRequired,
  updatePicklistItem,
  type NcicImportResult,
  type PicklistItem,
  type PicklistList,
  type PicklistRegion,
} from './api';
import {
  checkItem,
  findList,
  itemFilterThreshold,
  itemLimits,
  matchingItems,
  maxItemRows,
  nextOrder,
  parseOrder,
  type ItemErrors,
  type ItemFields,
} from './picklistLists';
import styles from './picklists.module.css';

/** How many of the codes the NCIC table lacks are listed after a load; the rest are counted. */
export const notInTableShown = 20;

export function PicklistItemsScreen({ type }: { type: string }) {
  const lists = useQuery(picklistListsQuery);
  const list = lists.data && findList(lists.data, type);

  useEffect(() => {
    document.title = `${list?.displayName ?? 'Picklist'} — Authority Records`;
  }, [list?.displayName]);

  if (lists.error) return <ProblemMessage error={lists.error} action="Could not load the picklists" />;
  if (!lists.data) return <p role="status">Loading the picklist…</p>;
  if (!list) {
    return (
      <>
        <Breadcrumb current="Not a picklist" />
        <PageHeader eyebrow="Administration" title="Not a picklist" />
        <p className={styles.note}>
          There is no picklist called “{type}”. <Link to="/admin/picklists">Choose one from the picklists</Link>.
        </p>
      </>
    );
  }
  // Keyed by the type, so another list's screen starts afresh: its filter, its dialogs and its messages.
  return <PicklistItems key={list.type} list={list} />;
}

function Breadcrumb({ current }: { current: string }) {
  return (
    <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
      <ol>
        <li>
          <Link to="/admin/picklists">Picklists</Link>
        </li>
        <li aria-current="page">{current}</li>
      </ol>
    </nav>
  );
}

type Editing = { kind: 'new' } | { kind: 'change'; item: PicklistItem };

function PicklistItems({ list }: { list: PicklistList }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminPicklists);
  const canEditItems = canManage && !list.regionLocked;
  const canLoadNcic = hasPermission(user, Permissions.adminCodeTables);
  const items = useQuery(picklistItemsQuery(list.type));
  const setting = useQuery(picklistSettingQuery(list.type));
  const region = useQuery({ ...picklistRegionQuery(list.type), enabled: list.fromRegion });
  const [filter, setFilter] = useState('');
  const [editing, setEditing] = useState<Editing>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  // The change being sent ('ncic' for the NCIC load, 'defaults' for the missing default items), so only one goes at a time.
  const [pending, setPending] = useState<string>();
  const busy = pending !== undefined;
  const [imported, setImported] = useState<NcicImportResult>();

  const bindings = useShortcuts({
    new: canEditItems && !editing && items.data ? () => setEditing({ kind: 'new' }) : undefined,
  });

  // Every picklist read, the pickers' included, so a switched-off item leaves them and a new one joins.
  const refresh = () => queryClient.invalidateQueries({ queryKey: picklistKeys.root });

  /** Sends one change; true when the server took it. */
  const run = async (key: string, action: string, change: () => Promise<unknown>, done?: string) => {
    if (busy) return false;
    setPending(key);
    setProblem(undefined);
    setNotice(undefined);
    try {
      await change();
      if (done) setNotice(done);
      return true;
    } catch (error) {
      setProblem({ error, action });
      return false;
    } finally {
      await refresh();
      setPending(undefined);
    }
  };

  const toggleActive = async (item: PicklistItem) => {
    const done = await run(
      item.id,
      item.isActive ? `Could not switch off ${item.label}` : `Could not switch on ${item.label}`,
      () => setPicklistItemActive(item.id, !item.isActive),
      item.isActive
        ? `“${item.label}” is switched off: the lists no longer offer it, and the records that hold it keep it.`
        : `“${item.label}” is switched on: the lists offer it again.`,
    );
    // An item that can never be switched off loses its switch once it is on again: keep the focus in its row.
    if (done && !item.isActive && item.cannotBeSwitchedOff)
      focusWhenPresent(() => document.getElementById(changeButtonId(item)));
  };

  const setRequired = (isRequired: boolean) =>
    run(
      'required',
      'Could not change whether a value is required',
      () => setPicklistRequired(list.type, isRequired),
      isRequired
        ? `A value from ${list.displayName} is now required on the record pages that use it.`
        : `A value from ${list.displayName} is now optional.`,
    );

  const loadNcic = async () => {
    setImported(undefined);
    // The result says what was added, in place of a notice.
    await run('ncic', 'Could not load the NCIC codes', async () => setImported(await importNcicTable(list.type)));
  };

  const addDefaults = async () => {
    await run('defaults', 'Could not add the default items', async () => {
      const { added } = await addMissingDefaults(list.type);
      setNotice(
        added.length > 0
          ? `Added to ${list.displayName}: ${added.map((d) => d.label).join(', ')}.`
          : `Nothing was added: ${list.displayName} has no default items left to add.`,
      );
    });
    // The button goes with what it offered, or with a lock the region has set since: the items are the next thing to look at.
    focusIfLost(() => document.getElementById('items-heading'));
  };

  const shown = items.data ? matchingItems(items.data, filter) : [];

  return (
    <>
      <Breadcrumb current={list.displayName} />
      <PageHeader
        eyebrow="Picklist"
        title={list.displayName}
        meta={
          <>
            {list.description} <code>{list.type}</code>
          </>
        }
        actions={
          canEditItems && (
            <Button variant="primary" onPress={() => setEditing({ kind: 'new' })} isDisabled={!items.data}>
              <Plus aria-hidden="true" />
              Add item
              {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
            </Button>
          )
        }
      />
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}

      {list.fromRegion && <RegionNote locked={list.regionLocked} region={region.data} />}
      {region.error && <ProblemMessage error={region.error} action="Could not read which items came from the region" />}

      {setting.error ? (
        <ProblemMessage error={setting.error} action="Could not read whether a value is required" />
      ) : (
        setting.data && (
          <CheckboxField
            label="Required on the record pages"
            help="When on, a record page that uses this list asks for a value before it saves."
            isSelected={setting.data.isRequired}
            onChange={(on) => void setRequired(on)}
            isDisabled={!canManage || (busy && pending !== 'required')}
          />
        )
      )}

      {list.ncicTable && (
        <section className={styles.panel} aria-labelledby="ncic-heading">
          <h2 id="ncic-heading" className={styles.panelHeading}>
            NCIC code table
          </h2>
          <p>
            The NCIC <strong>{list.ncicTable.field}</strong> table ({list.ncicTable.title}) holds{' '}
            <strong>{list.ncicTable.codeCount.toLocaleString('en-US')}</strong> codes, from the FBI's codes as{' '}
            {list.ncicTable.source} published them. Loading adds the codes this list does not have yet. It never
            removes, relabels or switches on an item that is already here.
          </p>
          <p className={styles.note}>
            NIEM is a public copy of the FBI's codes and can lag its technical updates. Your agency's current NCIC Code
            Manual, from your CJIS Systems Agency, is the authority: check new or changed codes against it.
          </p>
          {imported && <NcicResult result={imported} onDismiss={() => setImported(undefined)} />}
          {canLoadNcic && (
            <div className={styles.panelActions}>
              <Button
                variant="primary"
                onPress={() => void loadNcic()}
                isPending={pending === 'ncic'}
                isDisabled={busy && pending !== 'ncic'}
              >
                Load NCIC codes
              </Button>
            </div>
          )}
        </section>
      )}

      {canEditItems && list.missingDefaults.length > 0 && (
        <section className={styles.panel} aria-labelledby="defaults-heading">
          <h2 id="defaults-heading" className={styles.panelHeading}>
            Default items this list does not have
          </h2>
          <ul>
            {list.missingDefaults.map((d) => (
              <li key={d.value}>
                {d.label} <code>{d.value}</code>
              </li>
            ))}
          </ul>
          <p>
            They are added after your own items, and nothing you have is changed or switched on. If two items then mean
            the same, switch off the one you do not use. Adding any other item to the list adds these too.
          </p>
          {list.type === 'ArrestType' && (
            <p className={styles.note}>
              If your agency has changed “Arrest types in NIBRS” or “Arrest types made on a warrant” in its settings,
              add the new codes there too.
            </p>
          )}
          <div className={styles.panelActions}>
            <Button
              variant="primary"
              onPress={() => void addDefaults()}
              isPending={pending === 'defaults'}
              isDisabled={busy && pending !== 'defaults'}
            >
              Add these items
            </Button>
          </div>
        </section>
      )}

      <h2 id="items-heading" tabIndex={-1} className={styles.sectionHeading}>
        Items
      </h2>
      {items.error ? (
        <ProblemMessage error={items.error} action="Could not load the items" />
      ) : !items.data ? (
        <p role="status">Loading the items…</p>
      ) : items.data.length === 0 ? (
        <p className={styles.note}>No items yet.{canEditItems && ' Add the first one with Add item.'}</p>
      ) : (
        <>
          {items.data.length > itemFilterThreshold && (
            <div className={styles.filter}>
              <TextField
                label="Find an item"
                type="search"
                placeholder="Its code or part of its label"
                value={filter}
                onChange={setFilter}
                enterKeyHint="search"
                spellCheck={false}
              />
            </div>
          )}
          <p className={styles.count} role="status">
            {shown.length > maxItemRows
              ? `Showing the first ${maxItemRows.toLocaleString('en-US')} of ${shown.length.toLocaleString('en-US')} items. Type a code or part of a label to narrow the list.`
              : `${shown.length.toLocaleString('en-US')} of ${items.data.length.toLocaleString('en-US')} items.`}
          </p>
          <ItemTable
            items={shown.slice(0, maxItemRows)}
            canManage={canEditItems}
            region={region.data}
            pending={pending}
            onChange={(item) => setEditing({ kind: 'change', item })}
            onToggle={(item) => void toggleActive(item)}
          />
        </>
      )}

      {editing && (
        <ItemDialog
          list={list}
          item={editing.kind === 'change' ? editing.item : undefined}
          defaultOrder={nextOrder(items.data ?? [])}
          onCancel={() => setEditing(undefined)}
          onSaved={async (done) => {
            setEditing(undefined);
            setProblem(undefined);
            await refresh();
            setNotice(done);
          }}
        />
      )}
    </>
  );
}

/** Whose list it is, before the items: what the agency may change, and what a lock has put aside. */
function RegionNote({ locked, region }: { locked: boolean; region: PicklistRegion | undefined }) {
  if (!locked)
    return (
      <p className={styles.note}>
        Your region publishes this list. You can still change an item or add your own: what you change stays yours when
        the region publishes the list again.
      </p>
    );
  const aside = (region?.items ?? []).filter((i) => i.ownLabel);
  return (
    <StatusMessage kind="info" title="Locked by your region">
      <p>
        Every agency uses the region&rsquo;s items, so they are not added, changed or switched off here. Your
        region&rsquo;s administrator can change them. Records keep what they hold.
      </p>
      {aside.length > 0 && (
        <p>
          Your own wording comes back when the lock is lifted:{' '}
          {aside.map((i) => `“${i.ownLabel}” for ${i.label}`).join('; ')}.
        </p>
      )}
    </StatusMessage>
  );
}

function ItemTable({
  items,
  canManage,
  region,
  pending,
  onChange,
  onToggle,
}: {
  items: PicklistItem[];
  canManage: boolean;
  region: PicklistRegion | undefined;
  /** The change being sent: every other control waits, and the pressed one stays enabled so it keeps the focus. */
  pending: string | undefined;
  onChange: (item: PicklistItem) => void;
  onToggle: (item: PicklistItem) => void;
}) {
  // A switched-off item's row is muted and says so in words, never by colour alone.
  const text = (i: PicklistItem, value: string) => (
    <span className={i.isActive ? undefined : styles.inactive}>{value}</span>
  );
  const fromRegion = new Map(region?.items.map((i) => [i.itemId, i]));
  const columns: DataColumn<PicklistItem>[] = [
    {
      id: 'label',
      header: 'Label',
      width: 10,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => {
        const given = fromRegion.get(i.id);
        return (
          <>
            {text(i, i.label)}
            {given && given.label !== i.label && <span className={styles.regionLabel}>Region: {given.label}</span>}
          </>
        );
      },
    },
    {
      id: 'value',
      header: 'Code',
      width: 5,
      cell: (i) => <code className={i.isActive ? undefined : styles.inactive}>{i.value}</code>,
    },
    { id: 'order', header: 'Order', width: 4.5, align: 'end', cell: (i) => text(i, String(i.sortOrder)) },
    {
      id: 'status',
      header: 'Status',
      width: 10.5,
      phone: 'badge',
      cell: (i) => (
        <span className={styles.badges}>
          <span className={i.isActive ? styles.badgeOn : styles.badgeOff}>{i.isActive ? 'On' : 'Off'}</span>
          {fromRegion.has(i.id) ? (
            <span className={styles.badgeMuted}>From the region</span>
          ) : (
            i.isSystemDefault && <span className={styles.badgeMuted}>System default</span>
          )}
          {i.cannotBeSwitchedOff && <span className={styles.badgeMuted}>Always on</span>}
        </span>
      ),
    },
  ];
  if (canManage) {
    columns.push({
      id: 'actions',
      header: 'Actions',
      width: 16.5,
      wraps: true,
      cell: (i) => (
        <span className={styles.rowActions}>
          <Button id={changeButtonId(i)} onPress={() => onChange(i)} isDisabled={pending !== undefined}>
            <Pencil aria-hidden="true" />
            Change <span className="sr-only">{i.label}</span>
          </Button>
          {/* An item the server never lets an agency switch off (a NIBRS type of loss, an NCIC condition or caution, the
              premises address type) is not offered the switch; one that is somehow off can still be switched on. */}
          {!(i.isActive && i.cannotBeSwitchedOff) && (
            <Button
              onPress={() => onToggle(i)}
              isPending={pending === i.id}
              isDisabled={pending !== undefined && pending !== i.id}
            >
              {i.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
              {i.isActive ? 'Switch off' : 'Switch on'} <span className="sr-only">{i.label}</span>
            </Button>
          )}
        </span>
      ),
    });
  }
  return <DataTable label="Items" columns={columns} rows={items} rowKey={(i) => i.id} />;
}

const changeButtonId = (item: PicklistItem) => `change-${item.id}`;

function NcicResult({ result, onDismiss }: { result: NcicImportResult; onDismiss: () => void }) {
  const added =
    result.added === 0
      ? 'No codes added: this list already has every code in the table.'
      : `${result.added.toLocaleString('en-US')} codes added.${
          result.alreadyPresent > 0
            ? ` ${result.alreadyPresent.toLocaleString('en-US')} were already in the list and were left as they are.`
            : ''
        }`;
  const missing = result.notInTable;
  return (
    <StatusMessage kind="info" title={added} dismissible onDismiss={onDismiss}>
      {missing.length > 0 && (
        <>
          <p>
            {missing.length.toLocaleString('en-US')}{' '}
            {missing.length === 1 ? 'item in this list has a code' : 'items in this list have codes'} that the NCIC
            table does not:
          </p>
          <ul className={styles.notInTable}>
            {missing.slice(0, notInTableShown).map((m) => (
              <li key={m.value}>
                <code>{m.value}</code> {m.label}
                {m.isActive ? '' : ' (switched off)'}
              </li>
            ))}
            {missing.length > notInTableShown && (
              <li>and {(missing.length - notInTableShown).toLocaleString('en-US')} more</li>
            )}
          </ul>
          <p>
            Nothing was changed. NIBRS codes NCIC lacks, such as race P and ethnicity U, are needed for crime reporting
            and should stay; switch off any other code that should not be used.
          </p>
        </>
      )}
    </StatusMessage>
  );
}

function ItemDialog({
  list,
  item,
  defaultOrder,
  onCancel,
  onSaved,
}: {
  list: PicklistList;
  item: PicklistItem | undefined;
  defaultOrder: number;
  onCancel: () => void;
  onSaved: (done: string) => Promise<void>;
}) {
  const [fields, setFields] = useState<ItemFields>({
    value: item?.value ?? '',
    label: item?.label ?? '',
    sortOrder: String(item?.sortOrder ?? defaultOrder),
  });
  const [errors, setErrors] = useState<ItemErrors>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [focusAttempt, setFocusAttempt] = useState(0);
  const id = useId();
  const fieldId = (key: keyof ItemFields) => `${id}-${key}`;
  const set = (key: keyof ItemFields) => (value: string) => setFields((f) => ({ ...f, [key]: value }));
  // A 400 `validation` puts each message on its field (the validator's property names); anything else is a message.
  const server =
    problem instanceof ApiProblem && problem.problem.code === ProblemCodes.validation
      ? problem.problem.errors
      : undefined;
  const serverError = (key: string) => server?.[key]?.[0];
  const unplaced =
    server && Object.keys(server).some((k) => !['Value', 'Label', 'SortOrder'].includes(k)) ? problem : undefined;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkItem(fields, !item);
    setErrors(found);
    const sortOrder = parseOrder(fields.sortOrder);
    if (Object.keys(found).length || sortOrder === undefined) {
      setFocusAttempt((n) => n + 1);
      return;
    }
    const label = fields.label.trim();
    setBusy(true);
    setProblem(undefined);
    try {
      if (item) {
        await updatePicklistItem(item.id, { label, sortOrder });
        await onSaved(`“${label}” is saved.`);
      } else {
        await addPicklistItem(list.type, { value: fields.value.trim(), label, sortOrder });
        await onSaved(`“${label}” is added to ${list.displayName}.`);
      }
    } catch (err) {
      setProblem(err);
      setFocusAttempt((n) => n + 1);
    } finally {
      setBusy(false);
    }
  };

  const fieldError = {
    value: errors.value ?? serverError('Value'),
    label: errors.label ?? serverError('Label'),
    sortOrder: errors.sortOrder ?? serverError('SortOrder'),
  };

  // After a refused Add or Save the focus goes to the first field marked invalid, once the errors are rendered.
  useEffect(() => {
    if (!focusAttempt) return;
    const first = (['value', 'label', 'sortOrder'] as const).find((k) => fieldError[k]);
    if (first) document.getElementById(fieldId(first))?.focus();
    // Only a new attempt moves the focus, never a render while the user types.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [focusAttempt]);
  const other = problem !== undefined && (!server || unplaced !== undefined) ? problem : undefined;

  return (
    <FormDialog
      isOpen
      title={item ? `Change “${item.label}”` : `Add an item to ${list.displayName}`}
      onCancel={onCancel}
    >
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {item ? (
          <p className={styles.note}>
            Code <code>{item.value}</code>. A code never changes: the records that hold it keep it.
          </p>
        ) : (
          <TextField
            id={fieldId('value')}
            label="Code"
            description="Stored on the records that use it, and never changed afterwards. For an NCIC list, the NCIC code."
            isRequired
            // The dialog opens to ask for the item (the dialog pattern), so its first field takes the focus.
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus
            mono
            spellCheck={false}
            autoCapitalize="none"
            maxLength={itemLimits.value}
            value={fields.value}
            onChange={set('value')}
            error={fieldError.value}
          />
        )}
        <TextField
          id={fieldId('label')}
          label="Label"
          description="What the lists show."
          isRequired
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus={Boolean(item)}
          maxLength={itemLimits.label}
          value={fields.label}
          onChange={set('label')}
          error={fieldError.label}
        />
        <TextField
          id={fieldId('sortOrder')}
          label="Order"
          help="Its place in the list: lower numbers come first."
          isRequired
          inputMode="numeric"
          value={fields.sortOrder}
          onChange={set('sortOrder')}
          error={fieldError.sortOrder}
        />
        {other !== undefined && (
          <ProblemMessage error={other} action={item ? 'Could not save the item' : 'Could not add the item'} />
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            {item ? 'Save' : 'Add'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
