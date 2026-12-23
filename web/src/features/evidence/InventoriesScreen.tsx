// The counts of the property room (roadmap 1.11 PR 10a, D19; /api/v1/evidence-inventories): inventories, and audits for who may
// audit, newest first, and the form that opens one of a storage location and every location beneath it. A custodian opens an
// inventory; whoever holds evidence.audit opens an audit, which they conduct themselves: the people list does not say who else
// may audit, and the server refuses a conductor or witness who has handled that evidence since the last audit. One count of a
// location is open at a time (409). The filters, sort and page are in the URL.
import { useEffect, useId, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { SelectField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { Tabs } from '../../components/Tabs';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { locationsQuery, peopleQuery } from './api';
import { locationLabel } from './display';
import { EvidencePrintPointer } from './EvidenceParts';
import { asFieldErrors, placeServerErrors, without, type Errors } from './formErrors';
import {
  inventoryKeys,
  inventoryListQuery,
  inventoryWitnessesQuery,
  openInventory,
  type InventoryListItem,
  type InventoryListParams,
} from './inventoryApi';
import { InventorySort, type InventoryListSearch } from './inventorySearch';
import { inventoryKindLabels, inventoryStatusLabels, type InventoryKind, type InventoryStatus } from './labels';
import styles from './evidence.module.css';

const statusTone: Record<InventoryStatus, string | undefined> = {
  Open: styles.badgeWarning,
  Completed: undefined,
  Cancelled: styles.badgeNeutral,
};

export function InventoryStatusBadge({ status }: { status: InventoryStatus }) {
  return (
    <span className={[styles.badge, statusTone[status]].filter(Boolean).join(' ')}>
      {inventoryStatusLabels[status]}
    </span>
  );
}

/** The kinds of count the user may open and scan: an inventory with evidence.custody, an audit with evidence.audit. */
export const kindsToRun = (user: CurrentUser): InventoryKind[] => [
  ...(hasPermission(user, Permissions.evidenceCustody) ? (['Inventory'] as const) : []),
  ...(hasPermission(user, Permissions.evidenceAudit) ? (['Audit'] as const) : []),
];

const every = 'every';

export function InventoriesScreen({ params }: { params: InventoryListParams }) {
  const navigate = useNavigate({ from: '/evidence/inventories' });
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: page, error, isFetching } = useQuery(inventoryListQuery(params));
  const locations = useQuery(locationsQuery);
  const kinds = kindsToRun(user);
  const canAudit = hasPermission(user, Permissions.evidenceAudit);
  const [opening, setOpening] = useState(false);
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  useEffect(() => {
    document.title = 'Inventories and audits — Authority Records';
  }, []);

  const update = (change: Partial<InventoryListSearch>) =>
    void navigate({ search: (prev: InventoryListSearch) => ({ ...prev, page: undefined, ...change }) });
  const filtered = Boolean(params.kind || params.location || params.status);

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title="Inventories and audits"
        meta="Counts of what is on the shelves against what the records place there"
        actions={
          <div className={styles.headerActions}>
            <Link className={styles.secondaryLink} to="/evidence" search={{}}>
              All evidence
            </Link>
            {kinds.length > 0 && !opening && (
              <Button variant="primary" onPress={() => setOpening(true)}>
                <Plus aria-hidden="true" />
                Open a count
              </Button>
            )}
          </div>
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {opening && (
        <OpenForm
          user={user}
          kinds={kinds}
          onOpened={(id) => void navigate({ to: '/evidence/inventories/$inventoryId', params: { inventoryId: id } })}
          onCancel={() => setOpening(false)}
        />
      )}
      <Tabs
        label="Counts"
        tabs={[
          { key: every, label: 'All counts' },
          ...Object.entries(inventoryStatusLabels).map(([key, label]) => ({ key, label })),
        ]}
        selectedKey={params.status ?? every}
        onSelect={(key) => update({ status: key === every ? undefined : key })}
      >
        <div className={styles.column}>
          <div className={styles.filters}>
            {canAudit && (
              <SelectField
                label="Kind"
                options={[
                  { id: '', label: 'Inventories and audits' },
                  { id: 'Inventory', label: 'Inventories only' },
                  { id: 'Audit', label: 'Audits only' },
                ]}
                selectedKey={params.kind ?? ''}
                onSelectionChange={(key) => update({ kind: key || undefined })}
              />
            )}
            <SelectField
              label="Storage location"
              help="Counts of it, and of the locations inside it."
              options={[
                { id: '', label: 'Every location' },
                ...(locations.data ?? []).map((l) => ({ id: l.id, label: locationLabel(l, locations.data ?? []) })),
                ...(params.location && locations.data && !locations.data.some((l) => l.id === params.location)
                  ? [{ id: params.location, label: 'A location no longer in use' }]
                  : []),
              ]}
              selectedKey={params.location ?? ''}
              onSelectionChange={(key) => update({ location: key || undefined })}
            />
          </div>
          {error ? (
            <ProblemMessage error={error} action="Could not load the counts" />
          ) : (
            <div className={styles.listCard}>
              <DataTable
                label="Counts"
                columns={columns(when)}
                rows={page?.items ?? []}
                rowKey={(c) => c.id}
                rowHref={(c) => `/app/evidence/inventories/${c.id}`}
                sort={{ key: params.sort, descending: params.desc }}
                onSortChange={(s) => update({ sort: s.key, desc: s.descending })}
                isLoading={isFetching}
                empty={filtered ? 'No counts match.' : 'No count has been opened yet.'}
              />
              {page && (
                <Pager
                  label="Count pages"
                  page={page.pageNumber}
                  pageSize={page.pageSize}
                  totalCount={page.totalCount}
                  onPageChange={(p) => update({ page: p })}
                  onPageSizeChange={(size) => update({ size })}
                />
              )}
            </div>
          )}
        </div>
      </Tabs>
    </>
  );
}

const columns = (when: (utc: string) => string): DataColumn<InventoryListItem>[] => [
  {
    id: 'number',
    header: 'Number',
    width: 10,
    sortKey: InventorySort.number,
    isRowHeader: true,
    phone: 'title',
    cell: (c) => (
      <span className={styles.tag}>
        {inventoryKindLabels[c.kind]} {c.recordNumber}
      </span>
    ),
  },
  { id: 'status', header: 'Status', width: 7, phone: 'badge', cell: (c) => <InventoryStatusBadge status={c.status} /> },
  { id: 'location', header: 'Location counted', width: 10, cell: (c) => c.locationPath },
  { id: 'opened', header: 'Opened', width: 11.5, sortKey: InventorySort.opened, cell: (c) => when(c.openedAtUtc) },
  { id: 'conductor', header: 'Conducted by', width: 7.5, cell: (c) => c.conductorName },
  {
    id: 'expected',
    header: 'Expected',
    width: 6,
    align: 'end',
    cell: (c) => c.expectedCount.toLocaleString(),
  },
  {
    id: 'discrepancies',
    header: 'Discrepancies',
    width: 8,
    align: 'end',
    cell: (c) =>
      c.discrepancyCount === null ? <span className={styles.muted}>—</span> : c.discrepancyCount.toLocaleString(),
  },
];

const me = 'me';

/** Opens a count: its kind, the location counted with all inside it, who conducts it and who else is there. */
function OpenForm({
  user,
  kinds,
  onOpened,
  onCancel,
}: {
  user: CurrentUser;
  kinds: InventoryKind[];
  onOpened: (id: string) => void;
  onCancel: () => void;
}) {
  const formId = `open-count-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  const locations = useQuery(locationsQuery);
  const people = useQuery(peopleQuery);
  const witnesses = useQuery(inventoryWitnessesQuery);
  const [v, setV] = useState<Record<string, string>>({ kind: kinds[0] ?? '', conductor: me, witness: '' });
  const [errors, setErrors] = useState<Errors>({});
  const [other, setOther] = useState<string[]>([]);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [submitCount, setSubmitCount] = useState(0);
  useReportUnsaved(Boolean(v.location));
  const set = (name: string, value: string) => {
    setV((prev) => ({ ...prev, [name]: value }));
    setErrors((prev) => without(prev, name));
  };
  const isAudit = v.kind === 'Audit';
  // An audit is conducted by who opens it: nothing here says who else may audit.
  const conductor = isAudit ? me : (v.conductor ?? me);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setProblem(undefined);
    setOther([]);
    const found: Errors = {};
    if (!v.location) found.location = 'Choose the location to count.';
    if (v.witness && v.witness === conductor) found.witness = 'The witness is someone other than who conducts it.';
    setErrors(found);
    setSubmitCount((n) => n + 1);
    if (Object.keys(found).length > 0) return;
    setBusy(true);
    try {
      const opened = await openInventory({
        kind: v.kind as InventoryKind,
        locationId: v.location ?? '',
        conductorUserId: conductor === me ? null : conductor,
        witnessUserId: v.witness === me ? user.userId : v.witness || null,
      });
      await queryClient.invalidateQueries({ queryKey: inventoryKeys.all });
      onOpened(opened.id);
    } catch (e) {
      const placed = placeServerErrors(
        e,
        (key) =>
          ({ locationid: 'location', conductoruserid: 'conductor', witnessuserid: 'witness', kind: 'kind' })[key],
        { 'evidence-inventory.location': 'location', 'evidence-inventory.witness': 'witness' },
      );
      if (placed) {
        setErrors(placed.errors);
        setOther(placed.other);
      } else setProblem(e);
      setBusy(false);
    }
  };

  const id = (name: string) => fieldId(formId, name);
  const others = people.data ?? [];
  const meOption = { id: me, label: user.displayName ? `Me (${user.displayName})` : 'Me' };
  return (
    <section className={styles.card} aria-labelledby={`${formId}-title`}>
      <h2 id={`${formId}-title`} className={styles.cardTitle}>
        Open a count
      </h2>
      <Form id={formId} label="Open a count" onSubmit={(e) => void submit(e)} className={styles.actForm}>
        <p>
          It records every item the system places in the location now, and in those inside it. Then scan what is on the
          shelves: the count says what is missing, misplaced or unexpected.
        </p>
        <ErrorSummary
          formId={formId}
          errors={asFieldErrors(errors)}
          labels={{ kind: 'Kind', location: 'Location to count', conductor: 'Conducted by', witness: 'Witness' }}
          other={other}
          submitCount={submitCount}
        />
        {problem !== undefined && (
          <ProblemMessage error={problem} action="The count was not opened" onDismiss={() => setProblem(undefined)} />
        )}
        {kinds.length > 1 && (
          <SelectField
            id={id('kind')}
            label="Kind"
            isRequired
            options={kinds.map((k) => ({ id: k, label: inventoryKindLabels[k] }))}
            selectedKey={v.kind}
            onSelectionChange={(key) => {
              set('kind', key);
              // Who opens an audit conducts it.
              if (key === 'Audit' && v.witness === me) set('witness', '');
            }}
            error={errors.kind}
          />
        )}
        {isAudit && (
          <p className={styles.muted}>
            You conduct the audit. Neither you nor the witness may have recorded an act on evidence kept here since its
            last completed audit.
          </p>
        )}
        <SelectField
          id={id('location')}
          label="Location to count"
          isRequired
          help="With every location inside it. A location is in one open count at a time."
          options={(locations.data ?? []).map((l) => ({ id: l.id, label: locationLabel(l, locations.data ?? []) }))}
          selectedKey={v.location}
          onSelectionChange={(key) => set('location', key)}
          placeholder={locations.isLoading ? 'Loading the locations…' : 'Choose a location'}
          error={errors.location}
        />
        {!isAudit && (
          <SelectField
            id={id('conductor')}
            label="Conducted by"
            isRequired
            options={[meOption, ...others.filter((p) => p.isCustodian).map((p) => ({ id: p.userId, label: p.name }))]}
            selectedKey={conductor}
            onSelectionChange={(key) => {
              set('conductor', key);
              // Who conducts it is not its witness as well.
              if (key === v.witness) set('witness', '');
            }}
            error={errors.conductor}
          />
        )}
        <SelectField
          id={id('witness')}
          label="Witness"
          help="A second person there for the count, named in its record. They are not asked to confirm it."
          // Any active user of the agency, a commander or an auditor too (they record nothing in the system). The list leaves out the user
          // reading it, who may stand by while another custodian counts.
          options={[
            { id: '', label: 'No witness' },
            ...(conductor === me ? [] : [meOption]),
            ...(witnesses.data ?? []).map((p) => ({ id: p.userId, label: p.name })),
          ]}
          selectedKey={v.witness ?? ''}
          onSelectionChange={(key) => set('witness', key)}
          error={errors.witness}
        />
        {witnesses.error && (
          <ProblemMessage error={witnesses.error} action="Could not load the people to choose from" />
        )}
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isDisabled={busy} isPending={busy}>
            {isAudit ? 'Open the audit' : 'Open the inventory'}
          </Button>
          <Button variant="quiet" onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
        </div>
      </Form>
    </section>
  );
}
