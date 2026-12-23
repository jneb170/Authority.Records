// One count of the property room (roadmap 1.11 PR 10a, D19; GET /api/v1/evidence-inventories/{id}): what was counted and by whom,
// the totals, and its tags by what the count says of them. While it is open, whoever may run it scans the shelves: a location's
// label (LOC: and its code) says where they stand, each tag after it is sent at once, and what the count says of it is announced
// and listed. Completing it finds what was expected and never scanned; it moves nothing, so each discrepancy is then resolved
// with an ordinary custody act on the item. Its discrepancy report prints once it is completed. An item the user may not see
// shows as its tag alone.
import { useCallback, useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { ProblemCodes, isProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { Form } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { Tabs } from '../../components/Tabs';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { claimFocus } from '../../layout/focusHeading';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { locationsQuery } from './api';
import { locationLabel } from './display';
import { EvidencePrintPointer, useEvidenceLabels } from './EvidenceParts';
import { DiscrepancyReport } from './EvidencePrints';
import { InventoryStatusBadge, kindsToRun } from './InventoriesScreen';
import {
  cancelInventory,
  completeInventory,
  inventoryKeys,
  inventoryQuery,
  type Inventory,
  type InventoryLine,
  type InventoryView,
} from './inventoryApi';
import type { InventoryViewSearch } from './inventorySearch';
import {
  inventoryKindLabels,
  inventoryResultLabels,
  inventoryShowLabels,
  statusLabels,
  type InventoryResult,
  type InventoryShow,
} from './labels';
import { subtreeOf } from './locationTree';
import { useScanQueue } from './scanQueue';
import { TagScanField } from './TagField';
import styles from './evidence.module.css';

/** How long after the last scan the totals and tags are read again: each reading is a logged view of the count. */
const refreshAfterMs = 3_000;

/** How many of this session's scans the page lists. */
const listedScans = 50;

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function InventoryScreen({ id, view }: { id: string; view: InventoryView }) {
  const valid = uuid.test(id);
  const { data, error, isFetching } = useQuery({ ...inventoryQuery(id, view), enabled: valid });
  if (data) return <InventoryPage count={data} view={view} isFetching={isFetching} />;
  if (!valid || isProblem(error, ProblemCodes.notFound)) return <InventoryNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the count" />;
  return <p aria-busy="true">Loading the count…</p>;
}

function InventoryNotFound() {
  useEffect(() => {
    document.title = 'Count not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Evidence"
        title="Count not found"
        meta="There is no count at this address that you can open."
      />
      <OtherAgencyHint />
      <Link to="/evidence/inventories" search={{}}>
        Back to the inventories and audits
      </Link>
    </>
  );
}

/** Who may scan and complete it: an inventory, any custodian; an audit, its conductor alone. */
export const mayRun = (count: Pick<Inventory, 'kind' | 'conductorUserId'>, user: CurrentUser) =>
  kindsToRun(user).includes(count.kind) && (count.kind !== 'Audit' || count.conductorUserId === user.userId);

/** Who may cancel it: whoever may run one of its kind and, for an inventory, whoever may audit. */
export const mayCancel = (count: Pick<Inventory, 'kind'>, user: CurrentUser) =>
  kindsToRun(user).includes(count.kind) || hasPermission(user, Permissions.evidenceAudit);

function InventoryPage({ count, view, isFetching }: { count: Inventory; view: InventoryView; isFetching: boolean }) {
  const navigate = useNavigate({ from: '/evidence/inventories/$inventoryId' });
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: settings } = useAgencySettings();
  const labels = useEvidenceLabels();
  const [waiting, setWaiting] = useState(0);
  const [asking, setAsking] = useState<'complete' | 'cancel'>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [done, setDone] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const isOpen = count.status === 'Open';
  const title = `${inventoryKindLabels[count.kind]} ${count.recordNumber}`;
  const noun = inventoryKindLabels[count.kind].toLowerCase();
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  const refresh = useCallback(
    () => queryClient.invalidateQueries({ queryKey: inventoryKeys.detail(count.id) }),
    [queryClient, count.id],
  );
  const update = (change: Partial<InventoryViewSearch>) =>
    void navigate({ search: (prev: InventoryViewSearch) => ({ ...prev, page: undefined, ...change }) });
  const closed = async (text: string) => {
    setAsking(undefined);
    await queryClient.invalidateQueries({ queryKey: inventoryKeys.all });
    setDone(text);
    requestAnimationFrame(() => doneRef.current?.focus());
  };
  const askToComplete = async () => {
    // The question says how many are still to find: read afresh, since others may be scanning too.
    setBusy(true);
    setProblem(undefined);
    await refresh();
    setBusy(false);
    setAsking('complete');
  };
  const complete = async () => {
    setAsking(undefined);
    setBusy(true);
    try {
      await completeInventory(count.id);
      await closed(`The ${noun} is completed. Resolve each discrepancy with a custody act on its item.`);
    } catch (e) {
      setProblem(e);
      void refresh();
    } finally {
      setBusy(false);
    }
  };

  const shows = (Object.keys(inventoryShowLabels) as InventoryShow[]).filter((s) => isOpen || s !== 'StillToFind');
  const totalOf: Record<InventoryShow, number | undefined> = {
    Discrepancies: count.totals.discrepancies,
    StillToFind: count.totals.stillToFind,
    MovedDuringCount: count.totals.movedDuringCount,
    Found: count.totals.found,
    All: undefined,
  };
  const toFind = count.totals.stillToFind;

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title={title}
        meta={
          <span className={styles.headerActions}>
            <InventoryStatusBadge status={count.status} />
            <span>{count.locationPath}</span>
          </span>
        }
        actions={
          <Link className={styles.secondaryLink} to="/evidence/inventories" search={{}}>
            All counts
          </Link>
        }
      />
      <div ref={doneRef} tabIndex={-1}>
        {done && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        )}
      </div>
      <div className={styles.layout}>
        <div className={styles.column}>
          {isOpen && mayRun(count, user) && <ScanSection count={count} onChanged={refresh} onWaiting={setWaiting} />}
          <section className={styles.card} aria-labelledby="count-tags-title">
            <h2 id="count-tags-title" className={styles.cardTitle}>
              What the count says
            </h2>
            <Tabs
              label="Tags of the count"
              tabs={shows.map((key) => ({ key, label: inventoryShowLabels[key], count: totalOf[key] }))}
              selectedKey={view.show}
              onSelect={(key) => update({ show: key === 'Discrepancies' ? undefined : key })}
            >
              <div className={styles.listCard}>
                <DataTable
                  label={inventoryShowLabels[view.show]}
                  columns={lineColumns(labels.category)}
                  rows={count.lines.items}
                  rowKey={(l) => l.tagNumber}
                  isLoading={isFetching}
                  empty={emptyText(view.show, isOpen)}
                />
                <Pager
                  label="Tag pages"
                  page={count.lines.pageNumber}
                  pageSize={count.lines.pageSize}
                  totalCount={count.lines.totalCount}
                  onPageChange={(page) => update({ page })}
                  onPageSizeChange={(size) => update({ size })}
                />
              </div>
            </Tabs>
          </section>
        </div>
        <div className={styles.column}>
          <section className={styles.card} aria-labelledby="count-facts-title">
            <h2 id="count-facts-title" className={styles.cardTitle}>
              The count
            </h2>
            <dl className={styles.facts}>
              <Fact label="Counted" wide>
                {count.locationPath}, with every location inside it
              </Fact>
              <Fact label="Opened">
                {when(count.openedAtUtc)} by {count.openedByName}
              </Fact>
              <Fact label="Conducted by">{count.conductorName}</Fact>
              {count.witnessUserId && <Fact label="Witness">{count.witnessName ?? 'A user with no name set'}</Fact>}
              {count.completedAtUtc && (
                <Fact label="Completed">
                  {when(count.completedAtUtc)} by {count.closedByName ?? 'a user with no name set'}
                </Fact>
              )}
              {count.cancelledAtUtc && (
                <Fact label="Cancelled">
                  {when(count.cancelledAtUtc)} by {count.closedByName ?? 'a user with no name set'}
                </Fact>
              )}
              {count.cancelReason && (
                <Fact label="Why it was cancelled" wide>
                  <span className={styles.prewrap}>{count.cancelReason}</span>
                </Fact>
              )}
              <Fact label="Expected when opened">{count.expectedCount.toLocaleString()}</Fact>
              {isOpen && <Fact label="Still to find">{toFind.toLocaleString()}</Fact>}
              <Fact label="Found">{count.totals.found.toLocaleString()}</Fact>
              <Fact label="Found elsewhere">{count.totals.foundElsewhere.toLocaleString()}</Fact>
              <Fact label="Unexpected">{count.totals.unexpected.toLocaleString()}</Fact>
              <Fact label="Unknown tags">{count.totals.unknownTag.toLocaleString()}</Fact>
              {!isOpen && <Fact label="Missing">{count.totals.missing.toLocaleString()}</Fact>}
              <Fact label="Moved during the count">{count.totals.movedDuringCount.toLocaleString()}</Fact>
            </dl>
            {problem !== undefined && (
              <ProblemMessage error={problem} action="The count is as it was" onDismiss={() => setProblem(undefined)} />
            )}
            {isOpen && (mayRun(count, user) || mayCancel(count, user)) && (
              <div className={styles.actions}>
                {mayRun(count, user) && (
                  <Button
                    variant="primary"
                    onPress={() => void askToComplete()}
                    isDisabled={busy || waiting > 0}
                    isPending={busy}
                  >
                    Complete the {noun}
                  </Button>
                )}
                {mayCancel(count, user) && (
                  <Button onPress={() => setAsking('cancel')} isDisabled={busy}>
                    Cancel the {noun}
                  </Button>
                )}
              </div>
            )}
            {isOpen && !mayRun(count, user) && count.kind === 'Audit' && (
              <p className={styles.muted}>Only its conductor scans and completes an audit.</p>
            )}
          </section>
          {count.status === 'Completed' && (
            <DiscrepancyReport user={user} inventoryId={count.id} number={count.recordNumber} />
          )}
        </div>
      </div>
      <ConfirmDialog
        isOpen={asking === 'complete'}
        title={`Complete the ${noun}?`}
        confirmLabel={`Complete the ${noun}`}
        cancelLabel="Keep counting"
        confirmVariant="primary"
        onConfirm={() => void complete()}
        onCancel={() => setAsking(undefined)}
      >
        {toFind === 0
          ? 'Every item expected was scanned, or has moved since. Nothing can be scanned into it after.'
          : `${toFind === 1 ? 'One item expected here was' : `${toFind.toLocaleString()} items expected here were`} not scanned: each is recorded as missing from the count, unless an act moved it since the count opened. Nothing can be scanned into it after.`}
      </ConfirmDialog>
      <FormDialog isOpen={asking === 'cancel'} title={`Cancel the ${noun}`} onCancel={() => setAsking(undefined)}>
        <CancelForm
          count={count}
          noun={noun}
          onCancelled={() => closed(`The ${noun} is cancelled.`)}
          onKeep={() => setAsking(undefined)}
        />
      </FormDialog>
    </>
  );
}

function Fact({ label, children, wide }: { label: string; children: React.ReactNode; wide?: boolean }) {
  return (
    <div className={wide ? `${styles.fact} ${styles.factWide}` : styles.fact}>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  );
}

function emptyText(show: InventoryShow, isOpen: boolean): string {
  switch (show) {
    case 'Discrepancies':
      return isOpen ? 'No discrepancy so far.' : 'No discrepancy: everything was where the system places it.';
    case 'StillToFind':
      return 'Everything expected has been scanned, or has moved since the count opened.';
    case 'MovedDuringCount':
      return 'Nothing moved while it was open.';
    case 'Found':
      return isOpen ? 'Nothing found yet.' : 'Nothing was found.';
    default:
      return 'The count has no tags.';
  }
}

const resultTone: Record<InventoryResult, string | undefined> = {
  Expected: styles.badgeNeutral,
  Found: undefined,
  FoundElsewhere: styles.badgeWarning,
  Unexpected: styles.badgeWarning,
  UnknownTag: styles.badgeWarning,
  MovedDuringCount: styles.badgeNeutral,
  Missing: styles.badgeDanger,
};

function ResultBadge({ result }: { result: InventoryResult }) {
  return (
    <span className={[styles.badge, resultTone[result]].filter(Boolean).join(' ')}>
      {inventoryResultLabels[result]}
    </span>
  );
}

type CountedItem = NonNullable<InventoryLine['item']>;

/**
 * Where the system has the item now. An act that waits for a second person has not moved it, so what waits is said: a
 * destruction its witness has not confirmed, a report that it is missing.
 */
export function placeNow(item: CountedItem): string {
  const where =
    item.statusNow === 'InStorage' && item.disposedKindNow
      ? `Recorded as destroyed from ${item.locationPathNow ?? 'storage'}, not confirmed by the witness yet`
      : (item.locationPathNow ?? statusLabels[item.statusNow]);
  return item.isReportedMissingNow ? `${where}; reported missing, not confirmed yet` : where;
}

const lineColumns = (categoryLabel: (code: string) => string): DataColumn<InventoryLine>[] => [
  {
    id: 'tag',
    header: 'Tag',
    width: 8,
    isRowHeader: true,
    phone: 'title',
    cell: (l) =>
      l.item ? (
        <Link
          to="/evidence/$evidenceId"
          params={{ evidenceId: l.item.id }}
          className={`${styles.tag} ${styles.targetLink}`}
        >
          {l.tagNumber}
        </Link>
      ) : (
        <span className={styles.tag}>{l.tagNumber}</span>
      ),
  },
  { id: 'result', header: 'Result', width: 8, phone: 'badge', cell: (l) => <ResultBadge result={l.result} /> },
  {
    id: 'item',
    header: 'Category',
    width: 7,
    cell: (l) =>
      l.item ? (
        categoryLabel(l.item.categoryCode)
      ) : (
        <span className={styles.muted}>
          {l.result === 'UnknownTag' ? 'No item of the agency has this tag' : 'Not shown to you'}
        </span>
      ),
  },
  {
    id: 'scanned',
    header: 'Scanned in',
    width: 9,
    cell: (l) => l.scannedLocationPath ?? <span className={styles.muted}>Not scanned</span>,
  },
  {
    id: 'then',
    header: 'System had it in',
    width: 9,
    cell: (l) =>
      l.item ? (l.item.locationPathThen ?? statusLabels[l.item.statusThen]) : <span className={styles.muted}>—</span>,
  },
  {
    id: 'now',
    header: 'Now',
    width: 9,
    cell: (l) => (l.item ? placeNow(l.item) : <span className={styles.muted}>—</span>),
  },
];

interface Outcome {
  key: number;
  tag: string;
  result: InventoryResult;
  where: string;
}

/** The scan field, where the user stands, and what the count said of each tag scanned here. */
function ScanSection({
  count,
  onChanged,
  onWaiting,
}: {
  count: Inventory;
  onChanged: () => void;
  onWaiting: (n: number) => void;
}) {
  const { data: all, error } = useQuery(locationsQuery);
  const counted = subtreeOf(count.locationId, all ?? []);
  const [locationId, setLocationId] = useState(count.locationId);
  const [locationNote, setLocationNote] = useState<string>();
  const [outcomes, setOutcomes] = useState<Outcome[]>([]);
  const [scanned, setScanned] = useState(0);
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const nextKey = useRef(0);
  const here = counted.find((l) => l.id === locationId);

  const queue = useScanQueue(count.id, (tags, at) => {
    const where = counted.find((l) => l.id === at)?.name ?? count.locationPath;
    // The newest first, so the tag just scanned is where the eye is.
    const read = tags.map((t) => ({ key: nextKey.current++, tag: t.tagNumber, result: t.result, where })).reverse();
    setOutcomes((list) => [...read, ...list].slice(0, listedScans));
    setScanned((n) => n + tags.length);
    clearTimeout(timer.current);
    timer.current = setTimeout(onChanged, refreshAfterMs);
  });
  useEffect(() => () => clearTimeout(timer.current), []);
  // The scanner types into the tag field, so it takes focus in place of the page's heading.
  useEffect(() => claimFocus(field.current), []);
  useEffect(() => onWaiting(queue.waiting), [onWaiting, queue.waiting]);
  // Scans not recorded yet are lost with the page: leaving asks first.
  const leave = useUnsavedGuard(queue.waiting > 0);

  const last = outcomes[0];
  const note = [
    locationNote,
    last &&
      `Tag ${last.tag}: ${inventoryResultLabels[last.result].toLowerCase()} in ${last.where}. ${scanned} recorded.`,
    queue.waiting > 0 && `${queue.waiting} waiting to be recorded.`,
  ]
    .filter(Boolean)
    .join(' ');

  return (
    <section className={styles.card} aria-labelledby="count-scan-title">
      <h2 id="count-scan-title" className={styles.cardTitle}>
        Scan the shelves
      </h2>
      {error && <ProblemMessage error={error} action="Could not load the storage locations" />}
      <SelectField
        // A location chosen by its label shows as chosen (the field keeps its own choice otherwise).
        key={locationId}
        label="Where you are"
        help="The counted location, or one inside it. Scanning a location’s label (LOC: and its code) into the tag field changes it."
        options={
          counted.length > 0
            ? counted.map((l) => ({ id: l.id, label: locationLabel(l, all ?? []) }))
            : [{ id: count.locationId, label: count.locationPath }]
        }
        selectedKey={locationId}
        onSelectionChange={(key) => {
          setLocationId(key);
          setLocationNote(undefined);
          field.current?.focus();
        }}
      />
      <TagScanField
        label="Scan or type a tag"
        help="Enter after each. It is recorded at once, in the location above."
        inputRef={field}
        onTags={(tags) => {
          setLocationNote(undefined);
          queue.add(tags.map((tag) => ({ tag, locationId })));
        }}
        onLocation={(code) => {
          const found = counted.find((l) => l.code === code);
          if (found) setLocationId(found.id);
          setLocationNote(
            found
              ? `Now scanning in ${found.name} (${code}).`
              : `${code} is not a location of this count: still scanning in ${here?.name ?? count.locationPath}.`,
          );
        }}
      />
      <p className={styles.muted} role="status">
        {note || 'Nothing scanned yet.'}
      </p>
      {queue.problem !== undefined && (
        <>
          <ProblemMessage error={queue.problem} action={`${queue.waiting} scanned but not recorded`} />
          <div className={styles.actions}>
            <Button
              variant="primary"
              onPress={() => {
                queue.retry();
                field.current?.focus();
              }}
            >
              Try again
            </Button>
            <Button
              variant="quiet"
              onPress={() => {
                queue.drop();
                field.current?.focus();
              }}
            >
              Drop {queue.waiting === 1 ? 'this scan' : 'these scans'}
            </Button>
          </div>
        </>
      )}
      {outcomes.length > 0 && (
        <ul className={styles.scanned} aria-label="Scanned here, newest first">
          {outcomes.map((o) => (
            <li key={o.key} className={styles.scannedItem}>
              <span className={styles.tag}>{o.tag}</span>
              <ResultBadge result={o.result} />
              <span className={styles.muted}>{o.where}</span>
            </li>
          ))}
        </ul>
      )}
      <ConfirmDialog
        isOpen={leave.status === 'blocked'}
        title="Leave before the scans are recorded?"
        confirmLabel="Leave, and lose them"
        cancelLabel="Stay"
        onConfirm={() => leave.proceed?.()}
        onCancel={() => leave.reset?.()}
      >
        {queue.waiting === 1 ? 'One scan is' : `${queue.waiting} scans are`} not recorded yet.
      </ConfirmDialog>
    </section>
  );
}

const reasonMaxLength = 500;

function CancelForm({
  count,
  noun,
  onCancelled,
  onKeep,
}: {
  count: Inventory;
  noun: string;
  onCancelled: () => Promise<void>;
  onKeep: () => void;
}) {
  const formId = `cancel-count-${useId().replace(/:/g, '')}`;
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setProblem(undefined);
    if (!reason.trim()) return setError('Say why it is cancelled.');
    setBusy(true);
    try {
      await cancelInventory(count.id, reason.trim());
      await onCancelled();
    } catch (e) {
      setProblem(e);
      setBusy(false);
    }
  };
  return (
    <Form id={formId} label={`Cancel the ${noun}`} onSubmit={(e) => void submit(e)} className={styles.actForm}>
      <p>
        What was scanned stays in its record, and it does not count as completed. The location can then be counted
        again.
      </p>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="It was not cancelled" onDismiss={() => setProblem(undefined)} />
      )}
      <TextField
        label="Reason"
        isRequired
        multiline
        rows={3}
        // eslint-disable-next-line jsx-a11y/no-autofocus -- the dialog pattern: focus starts on its first field
        autoFocus
        value={reason}
        onChange={(x) => {
          setReason(x);
          setError(undefined);
        }}
        maxLength={reasonMaxLength}
        error={error}
      />
      <div className={styles.formActions}>
        <Button onPress={onKeep} isDisabled={busy}>
          Keep it open
        </Button>
        <Button type="submit" variant="danger" isDisabled={busy} isPending={busy}>
          Cancel the {noun}
        </Button>
      </div>
    </Form>
  );
}
