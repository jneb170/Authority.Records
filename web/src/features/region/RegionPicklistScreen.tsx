// One picklist as the region publishes it (roadmap 3.11, PR 12, D31): its items in order and whether it is locked, edited
// here and sent as a whole. Nothing is saved until it is published, and it is published only from a review that says what
// changes in each agency, because the agencies of a region did not choose each other and somebody has to tell them. An
// agency's own labels and items are never shown, only how many it has. An item once published can be switched off, never
// taken out: agencies hold it, and their records may name it.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ArrowDown, ArrowUp, Lock, Pencil, Plus, Power, PowerOff, Trash2 } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { CheckboxField, TextField } from '../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import {
  previewRegionPicklist,
  publishRegionPicklist,
  refreshRegionPicklists,
  regionPicklistQuery,
  withdrawRegionPicklist,
  type RegionPicklist,
  type RegionPicklistAgency,
} from './api';
import {
  agenciesWithout,
  checkDraftItem,
  draftProblem,
  effectChanges,
  effectKeeps,
  moveItem,
  picklistLimits,
  publishedNotice,
  sameDraft,
  type DraftErrors,
  type DraftItem,
} from './regionPicklists';
import styles from './region.module.css';

/** The list as edited, and the edition it was edited from: the server refuses to publish it over a newer one. */
interface Draft {
  items: DraftItem[];
  locked: boolean;
  edition: number;
}
type Editing = { kind: 'new' } | { kind: 'change'; item: DraftItem };
/** What is confirmed is what was reviewed: the list and its edition as they were then, whatever has loaded since. */
type Review = { kind: 'publish' | 'withdraw'; draft: Draft; agencies: RegionPicklistAgency[] };

const reviewButtonId = 'review-region-picklist';
const addButtonId = 'add-region-picklist-item';
const itemButtonId = (action: 'change' | 'up' | 'down', value: string) => `${action}-${value}`;

const isConflict = (error: unknown) => error instanceof ApiProblem && error.code === ProblemCodes.concurrency;

export function RegionPicklistScreen({ type }: { type: string }) {
  const { data, error } = useQuery(regionPicklistQuery(type));
  const missing = error instanceof ApiProblem && error.status === 404;
  const name = data?.name ?? (missing ? 'Not a picklist' : 'Region picklist');

  useEffect(() => {
    document.title = `${name} — Region picklists — Authority Records`;
  }, [name]);

  if (data) return <RegionPicklistEditor list={data} />;
  if (missing)
    return (
      <>
        <Breadcrumb current={name} />
        <PageHeader eyebrow="Region picklist" title={name} />
        <p className={styles.note}>
          The region can publish no picklist called “{type}”.{' '}
          <Link to="/region/picklists">Choose one from the region&rsquo;s picklists</Link>.
        </p>
      </>
    );
  if (error) return <ProblemMessage error={error} action="Could not load the region's picklist" />;
  return <p role="status">Loading the region&rsquo;s picklist…</p>;
}

function Breadcrumb({ current }: { current: string }) {
  return (
    <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
      <ol>
        <li>
          <Link to="/region/picklists">Region picklists</Link>
        </li>
        <li aria-current="page">{current}</li>
      </ol>
    </nav>
  );
}

function RegionPicklistEditor({ list }: { list: RegionPicklist }) {
  const queryClient = useQueryClient();
  const [edited, setEdited] = useState<Draft>();
  const [editing, setEditing] = useState<Editing>();
  const [review, setReview] = useState<Review>();
  const [checking, setChecking] = useState<Review['kind']>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [moved, setMoved] = useState('');

  const draft = edited ?? { items: list.items, locked: list.locked, edition: list.edition };
  const unsaved = edited !== undefined && !(sameDraft(edited.items, list.items) && edited.locked === list.locked);
  const guard = useUnsavedGuard(unsaved);
  const edit = (change: Partial<Draft>) => {
    setNotice(undefined);
    setProblem(undefined);
    setEdited({ ...draft, ...change });
  };
  const without = agenciesWithout(list.agencies);
  const refused = draftProblem(draft.items);

  const move = (item: DraftItem, by: -1 | 1) => {
    const at = draft.items.indexOf(item);
    const items = moveItem(draft.items, at, by);
    if (items === draft.items) return;
    edit({ items });
    const place = at + by;
    setMoved(`“${item.label}” is now ${place + 1} of ${items.length}.`);
    // At either end the pressed button can't be pressed again: the other one keeps the focus in the row.
    const atEnd = place === 0 || place === items.length - 1;
    if (atEnd) focusWhenPresent(() => document.getElementById(itemButtonId(place === 0 ? 'down' : 'up', item.value)));
  };
  const switchItem = (item: DraftItem) =>
    edit({ items: draft.items.map((i) => (i === item ? { ...i, isActive: !i.isActive } : i)) });
  const remove = (item: DraftItem) => {
    edit({ items: draft.items.filter((i) => i !== item) });
    focusWhenPresent(() => document.getElementById(addButtonId));
  };

  const ask = async (kind: Review['kind']) => {
    if (checking) return;
    setNotice(undefined);
    setProblem(undefined);
    setChecking(kind);
    try {
      const agencies = await previewRegionPicklist(list.type, kind === 'publish' ? draft : undefined);
      setReview({ kind, draft, agencies });
    } catch (e) {
      setProblem(e);
    } finally {
      setChecking(undefined);
    }
  };

  const loadNewest = async () => {
    setReview(undefined);
    setEdited(undefined);
    setProblem(undefined);
    await refreshRegionPicklists(queryClient);
    setNotice('This is the list as the region has it now.');
  };

  return (
    <>
      <Breadcrumb current={list.name} />
      <PageHeader
        eyebrow="Region picklist"
        title={list.name}
        meta={
          <>
            {list.description} <code>{list.type}</code>
          </>
        }
        actions={
          <Button id={addButtonId} onPress={() => setEditing({ kind: 'new' })}>
            <Plus aria-hidden="true" />
            Add item
          </Button>
        }
      />
      <ListState list={list} />
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not check what would change"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {without.length > 0 && (
        <StatusMessage
          kind="warning"
          title={list.published ? 'Not every agency has this list' : 'Not every agency has its own list back'}
        >
          <p>
            {list.published
              ? `${without.map((a) => a.name).join(', ')}: the list as published still has to be copied there. Review and publish it again to finish. The other agencies are not changed.`
              : `${without.map((a) => a.name).join(', ')}: what the region’s lock put aside still has to be given back. Stop publishing again to finish.`}
          </p>
        </StatusMessage>
      )}

      <h2 className={styles.sectionHead}>Items</h2>
      <p role="status" className="sr-only">
        {moved}
      </p>
      <ItemTable
        items={draft.items}
        onChange={(item) => setEditing({ kind: 'change', item })}
        onSwitch={switchItem}
        onMove={move}
        onRemove={remove}
      />

      <div className={styles.publish}>
        <CheckboxField
          label="Lock it for every agency"
          description="Every agency uses exactly these items, labels and order, and can’t change them. What an agency has of its own is put aside, not deleted, and comes back when the lock is lifted. Records keep what they hold."
          isSelected={draft.locked}
          onChange={(locked) => edit({ locked })}
        />
        {unsaved && <p className={styles.text}>Your changes are not saved until you publish the list.</p>}
        {refused && <p className={styles.text}>{refused}</p>}
        <div className={styles.actions}>
          <Button
            id={reviewButtonId}
            variant="primary"
            onPress={() => void ask('publish')}
            isPending={checking === 'publish'}
            isDisabled={refused !== undefined || checking === 'withdraw'}
          >
            Review and publish
          </Button>
          {unsaved && (
            <Button
              onPress={() => {
                setEdited(undefined);
                setProblem(undefined);
                focusWhenPresent(() => document.getElementById(reviewButtonId));
              }}
            >
              Discard changes
            </Button>
          )}
          {!unsaved && (list.published || without.length > 0) && (
            <Button
              onPress={() => void ask('withdraw')}
              isPending={checking === 'withdraw'}
              isDisabled={checking === 'publish'}
            >
              Stop publishing
            </Button>
          )}
        </div>
      </div>

      {list.published && <Agencies agencies={list.agencies} />}

      {editing && (
        <ItemDialog
          items={draft.items}
          item={editing.kind === 'change' ? editing.item : undefined}
          onCancel={() => setEditing(undefined)}
          onDone={(value, label) => {
            const { item } = editing.kind === 'change' ? editing : { item: undefined };
            edit({
              items: item
                ? draft.items.map((i) => (i === item ? { ...i, label } : i))
                : [...draft.items, { value, label, isActive: true, published: false, cannotBeSwitchedOff: false }],
            });
            setEditing(undefined);
          }}
        />
      )}
      {review && (
        <ReviewDialog
          list={list}
          review={review}
          onClose={() => setReview(undefined)}
          onLoadNewest={() => void loadNewest()}
          onDone={(message) => {
            setReview(undefined);
            setEdited(undefined);
            setNotice(message);
            focusAfterDialog(() => document.getElementById(reviewButtonId));
          }}
        />
      )}
      <ConfirmDialog
        isOpen={guard.status === 'blocked'}
        title="Leave without publishing?"
        confirmLabel="Leave"
        cancelLabel="Stay"
        onCancel={() => guard.reset?.()}
        onConfirm={() => guard.proceed?.()}
      >
        Your changes to {list.name} are not saved. Leaving discards them.
      </ConfirmDialog>
    </>
  );
}

function ListState({ list }: { list: RegionPicklist }) {
  if (!list.published)
    return (
      <p className={styles.note}>
        {list.edition === 0
          ? `The region does not publish this list: each agency has its own. ${
              list.items.length > 0
                ? `Below are the items agencies start with. ${
                    list.items.some((i) => !i.isActive)
                      ? 'One that only some states’ agencies start with is switched off. '
                      : ''
                  }Change them to suit the region, then publish.`
                : 'Agencies start with none. Add the items they should all have, then publish.'
            }`
          : 'The region has stopped publishing this list: each agency has its own. Below are the items it last published, for publishing them again.'}
      </p>
    );
  return (
    <div className={styles.listState}>
      <span className={styles.tag}>Published</span>
      {list.locked && (
        <span className={styles.lock}>
          <Lock aria-hidden="true" />
          Locked
        </span>
      )}
      <span className={styles.muted}>
        {list.locked
          ? 'Every agency uses exactly this list.'
          : 'Agencies have these items, and may change them or add their own.'}
      </span>
    </div>
  );
}

function ItemTable({
  items,
  onChange,
  onSwitch,
  onMove,
  onRemove,
}: {
  items: DraftItem[];
  onChange: (item: DraftItem) => void;
  onSwitch: (item: DraftItem) => void;
  onMove: (item: DraftItem, by: -1 | 1) => void;
  onRemove: (item: DraftItem) => void;
}) {
  const columns: DataColumn<DraftItem>[] = [
    {
      id: 'label',
      header: 'Label',
      width: 16,
      wraps: true,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => <span className={i.isActive ? undefined : styles.off}>{i.label}</span>,
    },
    { id: 'value', header: 'Code', width: 7, cell: (i) => <code>{i.value}</code> },
    {
      id: 'status',
      header: 'Status',
      width: 9,
      phone: 'badge',
      cell: (i) => (
        <span className={styles.rowActions}>
          <span className={styles.tag}>{i.isActive ? 'On' : 'Off'}</span>
          {!i.published && <span className={styles.tag}>New</span>}
          {i.cannotBeSwitchedOff && <span className={styles.tag}>Always on</span>}
        </span>
      ),
    },
    {
      id: 'actions',
      header: 'Actions',
      width: 22,
      wraps: true,
      cell: (i) => (
        <span className={styles.rowActions}>
          <Button id={itemButtonId('change', i.value)} onPress={() => onChange(i)}>
            <Pencil aria-hidden="true" />
            Change <span className="sr-only">{i.label}</span>
          </Button>
          {!i.cannotBeSwitchedOff && (
            <Button onPress={() => onSwitch(i)}>
              {i.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
              {i.isActive ? 'Switch off' : 'Switch on'} <span className="sr-only">{i.label}</span>
            </Button>
          )}
          {!i.cannotBeSwitchedOff && !i.published && (
            <Button onPress={() => onRemove(i)}>
              <Trash2 aria-hidden="true" />
              Remove <span className="sr-only">{i.label}</span>
            </Button>
          )}
          <span className={styles.arrows}>
            <Button
              id={itemButtonId('up', i.value)}
              aria-label={`Move ${i.label} up`}
              onPress={() => onMove(i, -1)}
              isDisabled={items[0] === i}
            >
              <ArrowUp aria-hidden="true" />
            </Button>
            <Button
              id={itemButtonId('down', i.value)}
              aria-label={`Move ${i.label} down`}
              onPress={() => onMove(i, 1)}
              isDisabled={items[items.length - 1] === i}
            >
              <ArrowDown aria-hidden="true" />
            </Button>
          </span>
        </span>
      ),
    },
  ];
  return (
    <DataTable
      label="Items"
      columns={columns}
      rows={items}
      rowKey={(i) => i.value}
      empty="No items yet. Add the first one with Add item."
    />
  );
}

/** What each agency keeps of its own beside the region's list; the agencies that simply have it are named together. */
function Agencies({ agencies }: { agencies: RegionPicklistAgency[] }) {
  const same = agencies.filter((a) => a.effect.hasList && effectKeeps(a.effect).length === 0);
  const own = agencies.filter((a) => a.effect.hasList && effectKeeps(a.effect).length > 0);
  return (
    <>
      <h2 className={styles.sectionHead}>Agencies</h2>
      {agencies.length === 0 && <p className={styles.note}>The region has no active agency yet.</p>}
      {same.length > 0 && <p className={styles.note}>Using the list as it is: {same.map((a) => a.name).join(', ')}.</p>}
      <ul className={styles.agencyList}>
        {own.map((a) => (
          <li key={a.agencyId}>
            <h3>{a.name}</h3>
            <Lines lines={effectKeeps(a.effect)} />
          </li>
        ))}
      </ul>
    </>
  );
}

const Lines = ({ lines }: { lines: string[] }) => (
  <ul>
    {lines.map((line) => (
      <li key={line}>{line}</li>
    ))}
  </ul>
);

/** Adds an item, or changes one's label: a code is what records hold, so it is typed once. */
function ItemDialog({
  items,
  item,
  onCancel,
  onDone,
}: {
  items: DraftItem[];
  item: DraftItem | undefined;
  onCancel: () => void;
  onDone: (value: string, label: string) => void;
}) {
  const [value, setValue] = useState('');
  const [label, setLabel] = useState(item?.label ?? '');
  const [errors, setErrors] = useState<DraftErrors>({});
  const id = useId();

  const submit = (e: FormEvent) => {
    e.preventDefault();
    const found = checkDraftItem(items, value, label, !item);
    setErrors(found);
    const first = found.value ? 'value' : found.label ? 'label' : undefined;
    if (first) document.getElementById(`${id}-${first}`)?.focus();
    else onDone(value.trim(), label.trim());
  };

  return (
    <FormDialog isOpen title={item ? `Change “${item.label}”` : 'Add an item'} onCancel={onCancel}>
      <form onSubmit={submit} noValidate className={styles.dialogForm}>
        {item ? (
          <p>
            Code <code>{item.value}</code>. A code never changes: the records that hold it keep it.
          </p>
        ) : (
          <TextField
            id={`${id}-value`}
            label="Code"
            description="Stored on records, and never changed once published. An agency’s item with the same code is matched to it."
            isRequired
            // The dialog opens to ask for the item (the dialog pattern), so its first field takes the focus.
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus
            mono
            spellCheck={false}
            autoCapitalize="none"
            maxLength={picklistLimits.value}
            value={value}
            onChange={setValue}
            {...(errors.value ? { error: errors.value } : {})}
          />
        )}
        <TextField
          id={`${id}-label`}
          label="Label"
          description="What the lists show."
          isRequired
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus={Boolean(item)}
          maxLength={picklistLimits.label}
          value={label}
          onChange={setLabel}
          {...(errors.label ? { error: errors.label } : {})}
        />
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary">
            {item ? 'Change' : 'Add'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

/** What the change does to each agency, and the one button that saves it. */
function ReviewDialog({
  list,
  review,
  onClose,
  onLoadNewest,
  onDone,
}: {
  list: RegionPicklist;
  review: Review;
  onClose: () => void;
  onLoadNewest: () => void;
  onDone: (message: string) => void;
}) {
  const queryClient = useQueryClient();
  const heading = useRef<HTMLHeadingElement>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const { draft } = review;
  const withdraw = review.kind === 'withdraw';
  const changed = review.agencies.filter((a) => effectChanges(a.effect).length > 0);
  const kept = review.agencies.filter((a) => effectKeeps(a.effect).length > 0);

  useEffect(() => heading.current?.focus(), []);

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      const result = withdraw
        ? await withdrawRegionPicklist(list.type, draft.edition)
        : await publishRegionPicklist(list.type, draft.items, draft.locked, draft.edition);
      await refreshRegionPicklists(queryClient);
      onDone(publishedNotice(list.name, result.copiedTo, result.notCopiedTo, withdraw));
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };

  return (
    // A save under way cannot be called off, so the dialog stays until it is known how it ended.
    <FormDialog
      isOpen
      title={withdraw ? `Stop publishing ${list.name}` : `Publish ${list.name}`}
      onCancel={() => !busy && onClose()}
    >
      <form onSubmit={(e) => void save(e)} noValidate className={styles.dialogForm}>
        <h3 ref={heading} tabIndex={-1}>
          Check before you {withdraw ? 'stop' : 'publish'}
        </h3>
        {withdraw && (
          <p>
            Every agency keeps the items it has, and may change them. An agency set up later starts from the
            product&rsquo;s own defaults.
          </p>
        )}
        {!withdraw && draft.locked && !list.locked && (
          <p>
            Locked, no agency can add, change or switch off an item of this list until you lift the lock. Tell them
            first.
          </p>
        )}
        {!withdraw && !draft.locked && list.locked && (
          <p>The lock is lifted: agencies get back what it put aside, and may change the list again.</p>
        )}
        {changed.length === 0 ? (
          <p>No agency&rsquo;s list changes.</p>
        ) : (
          <>
            <p>
              {changed.length} of {review.agencies.length} {review.agencies.length === 1 ? 'agency' : 'agencies'}{' '}
              {changed.length === 1 ? 'changes' : 'change'}:
            </p>
            <ul className={styles.agencyList}>
              {changed.map((a) => (
                <li key={a.agencyId}>
                  <h4>{a.name}</h4>
                  <Lines lines={effectChanges(a.effect)} />
                </li>
              ))}
            </ul>
          </>
        )}
        {kept.length > 0 && (
          <details className={styles.agencies}>
            <summary>What agencies keep of their own ({kept.length})</summary>
            <ul className={styles.agencyList}>
              {kept.map((a) => (
                <li key={a.agencyId}>
                  <h4>{a.name}</h4>
                  <Lines lines={effectKeeps(a.effect)} />
                </li>
              ))}
            </ul>
          </details>
        )}
        {isConflict(problem) ? (
          <StatusMessage kind="error" title="Not saved: this list has changed since you opened it">
            <p>Load the newest list and make your changes again. What you changed here is discarded.</p>
          </StatusMessage>
        ) : (
          problem !== undefined && (
            <ProblemMessage
              error={problem}
              action={withdraw ? 'Could not stop publishing the list' : 'Could not publish the list'}
            />
          )
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onClose} isDisabled={busy}>
            Back
          </Button>
          {isConflict(problem) ? (
            <Button variant="primary" onPress={onLoadNewest}>
              Load the newest list
            </Button>
          ) : (
            <Button type="submit" variant="primary" isPending={busy}>
              {withdraw ? 'Stop publishing' : 'Publish to the region'}
            </Button>
          )}
        </div>
      </form>
    </FormDialog>
  );
}
