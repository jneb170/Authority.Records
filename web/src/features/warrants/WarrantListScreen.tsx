// The warrant list (Documents/specs/1.16-warrants.md, "Screens"): active warrants by default, with the worklists the
// server keeps (needs attention, entry not checked, past stated expiry, the state file clear pending) as one filter.
// The status, needs, type and owner filters, sort and page live in the URL (listSearch.ts); a warrant, court case or
// record number lives in the history entry's state (components/typedSearch.ts) and goes in the POST body, so a number
// never travels in an address (#342). Each row opens the warrant.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { ListChecks, Plus, Search, X } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SelectField, TextField } from '../../components/fields';
import { typedSearchState, useTypedSearch } from '../../components/typedSearch';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList, type Everything } from '../../lists/listSettings';
import {
  WarrantSort,
  warrantListQuery,
  warrantOptionsQuery,
  type NeedsChoice,
  type StatusChoice,
  type WarrantListItem,
  type WarrantListParams,
} from './api';
import { AttentionBadges, CautionBadges, WarrantStatusBadge } from './WarrantBadges';
import { ownerLabel, owners, statusLabel, statuses, type StateFileOwner } from './labels';
import { needsChoices, readWarrantTyped, typedWarrantList as typedList } from './listSearch';
import styles from './warrants.module.css';

/** The subject as a list shows them: the name record's name, else the name as written on the warrant. */
export const subjectText = (w: Pick<WarrantListItem, 'subjectDisplayName' | 'subjectNameAsOnWarrant'>) =>
  w.subjectDisplayName ?? w.subjectNameAsOnWarrant;

export function WarrantListScreen({ params: inUrl }: { params: WarrantListParams }) {
  const navigate = useNavigate({ from: '/warrants' });
  const { hidden, everything } = useRecordList('warrants');
  const typed = readWarrantTyped(useTypedSearch(typedList));
  const params: WarrantListParams = { ...inUrl, q: typed.q?.trim() || undefined };
  const { data: page, error, isFetching } = useQuery(warrantListQuery(params));
  const { data: options } = useQuery(warrantOptionsQuery());
  const items = page?.items ?? [];
  const user = useCurrentUser();
  // As the new warrant's route: write, and name.read for its subject.
  const canCreate = hasPermission(user, Permissions.warrantWrite) && hasPermission(user, Permissions.nameRead);
  const canValidate = hasPermission(user, Permissions.warrantValidate);
  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/warrants/new' }) : undefined,
  });

  useEffect(() => {
    document.title = 'Warrants — Authority Records';
  }, []);

  // The filter form is remounted only when the filters change from outside it (Back, Forward, a link), so it shows the
  // filters of the list they restore; its own Search keeps it mounted, and the keyboard focus stays where it was.
  const filtersJson = filterKey(params);
  const applied = useRef<string | null>(null);
  // A counter, not the URL's key: Back to the URL the form started on must remount it too.
  const [formKey, setFormKey] = useState(0);
  const seen = useRef(filtersJson);
  useEffect(() => {
    if (filtersJson === seen.current) return;
    seen.current = filtersJson;
    if (filtersJson !== applied.current) setFormKey((k) => k + 1);
    applied.current = null;
  }, [filtersJson]);

  /** A change of the list: `q` into the history entry's state (when it is part of the change), the rest into the URL. */
  const update = (change: Partial<WarrantListParams> & Everything) => {
    const { q, ...inAddress } = change;
    void navigate({
      search: (prev: Partial<WarrantListParams>) => ({ ...prev, ...inAddress }),
      state: typedSearchState(typedList, 'q' in change ? { q } : undefined),
    });
  };

  const columns: DataColumn<WarrantListItem>[] = [
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 6,
      sortKey: WarrantSort.recordNumber,
      isRowHeader: true,
      phone: 'title',
      cell: (w) => <span className={styles.mono}>{w.recordNumber}</span>,
    },
    {
      id: 'warrantNumber',
      header: 'Warrant #',
      width: 8,
      cell: (w) => <span className={styles.mono}>{w.warrantNumber}</span>,
    },
    {
      id: 'type',
      header: 'Type',
      width: 8,
      cell: (w) => (
        <>
          {w.typeLabel ?? <span className={styles.muted}>Type not found</span>}
          {w.isSealed && <span className={styles.muted}> · Sealed</span>}
        </>
      ),
    },
    { id: 'subject', header: 'Subject', width: 9, cell: (w) => subjectText(w) },
    {
      id: 'cautions',
      wraps: true,
      header: 'Cautions',
      width: 8,
      cell: (w) =>
        w.cautions.length > 0 ? <CautionBadges cautions={w.cautions} /> : <span className={styles.muted}>None</span>,
    },
    { id: 'received', header: 'Received', width: 6.5, sortKey: WarrantSort.received, cell: (w) => w.receivedOn },
    {
      id: 'validationDue',
      header: 'Validation due',
      width: 6.5,
      cell: (w) => w.validationDueOn ?? <span className={styles.muted}>Not due</span>,
    },
    {
      id: 'status',
      header: 'Status',
      width: 5.5,
      phone: 'badge',
      cell: (w) => <WarrantStatusBadge status={w.status} />,
    },
    {
      // Its own column, so on a phone the flags are a labelled line rather than crowding the record number.
      id: 'attention',
      wraps: true,
      header: 'Needs',
      width: 8,
      cell: (w) =>
        w.attention.length > 0 ? (
          <AttentionBadges codes={w.attention} />
        ) : (
          <span className={styles.muted}>Nothing</span>
        ),
    },
  ];

  const total = page?.totalCount;
  return (
    <>
      <PageHeader
        eyebrow="Records"
        title="Warrants"
        meta={total !== undefined ? `${total.toLocaleString()} warrants` : 'Warrants'}
        actions={
          <>
            {canValidate && (
              <Link className={styles.secondaryLink} to="/warrants/validation">
                <ListChecks aria-hidden="true" />
                Validation worklist
              </Link>
            )}
            {canCreate && (
              <Link className={styles.primaryLink} to="/warrants/new">
                <Plus aria-hidden="true" />
                New warrant
                {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
              </Link>
            )}
          </>
        }
      />
      <p className={styles.note}>
        This agency's own file. Confirm a warrant with the court, and in the state file and NCIC, before acting on it.
      </p>
      <Filters
        key={formKey}
        params={params}
        types={options?.types ?? []}
        onApply={(f) => {
          applied.current = filterKey(f);
          update({ ...f, everything: everything(hasFilters(f)), page: 1 });
        }}
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load warrants" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Warrants"
            columns={columns}
            hidden={hidden}
            rows={items}
            rowKey={(w) => w.id}
            rowHref={(w) => `/app/warrants/${w.id}`}
            sort={{ key: params.sort, descending: params.desc }}
            onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
            isLoading={isFetching}
            empty={
              hasFilters(params)
                ? 'No warrants match your filters. Adjust or clear them to see more.'
                : "No active warrants in this agency's file."
            }
          />
          {page && (
            <Pager
              label="Warrant pages"
              page={page.pageNumber}
              pageSize={page.pageSize}
              totalCount={page.totalCount}
              onPageChange={(p) => update({ page: p })}
              onPageSizeChange={(size) => update({ size, page: 1 })}
            />
          )}
        </div>
      )}
    </>
  );
}

type FilterValues = Pick<WarrantListParams, 'q' | 'status' | 'needs' | 'typeId' | 'owner' | 'nameId'>;

/** The filters as one value, blank and absent alike, to tell the form's own search from outside navigation. */
function filterKey(p: FilterValues) {
  return JSON.stringify([p.q || null, p.status, p.needs ?? null, p.typeId ?? null, p.owner ?? null, p.nameId ?? null]);
}

function hasFilters(p: FilterValues) {
  // A person's warrants (nameId, from a link) count: Clear drops it, and the empty list does not say the file is empty.
  return Boolean(p.q || p.status !== 'Active' || p.needs || p.typeId || p.owner || p.nameId);
}

const statusOptions: { id: StatusChoice; label: string }[] = [
  ...statuses.map((s) => ({ id: s, label: statusLabel(s) })),
  { id: 'All', label: 'Any status' },
];

/** Every filter applies on Search (or Enter in the text box). */
function Filters({
  params,
  types,
  onApply,
}: {
  params: WarrantListParams;
  types: { id: string; label: string }[];
  onApply: (f: FilterValues) => void;
}) {
  const [values, setValues] = useState<FilterValues>({
    q: params.q,
    status: params.status,
    needs: params.needs,
    typeId: params.typeId,
    owner: params.owner,
    nameId: params.nameId,
  });
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply({ ...values, q: values.q?.trim() || undefined });
  };
  const searchBox = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const clear = () => {
    const empty: FilterValues = {
      q: undefined,
      status: 'Active',
      needs: undefined,
      typeId: undefined,
      owner: undefined,
      nameId: undefined,
    };
    setValues(empty);
    onApply(empty);
    // Clear disappears once nothing is filtered: put the focus back at the start of the form, not on the page.
    searchBox.current?.focus();
  };
  return (
    <form role="search" aria-label="Filter warrants" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Warrant #, court case # or record #"
        inputRef={searchBox}
        type="search"
        value={values.q ?? ''}
        onChange={(q) => setValues((v) => ({ ...v, q: q || undefined }))}
        // The warrant number's column width (Warrant.WarrantNumberMaxLength).
        maxLength={50}
        autoComplete="off"
      />
      <SelectField
        label="Status"
        options={statusOptions}
        selectedKey={values.status}
        onSelectionChange={(status) => setValues((v) => ({ ...v, status: (status || 'Active') as StatusChoice }))}
      />
      <SelectField
        label="Needs"
        options={[{ id: '', label: 'Anything' }, ...needsChoices]}
        selectedKey={values.needs ?? ''}
        onSelectionChange={(needs) =>
          setValues((v) => ({
            ...v,
            needs: (needs || undefined) as NeedsChoice,
            // These worklists reach past active warrants (a closing whose state file clear is pending, a late recall on
            // a served one): left on the default "Active", "clear" would always be empty.
            status: (needs === 'clear' || needs === 'attention') && v.status === 'Active' ? 'All' : v.status,
          }))
        }
      />
      <SelectField
        label="Type"
        options={[{ id: '', label: 'Any type' }, ...types.map((t) => ({ id: t.id, label: t.label }))]}
        selectedKey={values.typeId ?? ''}
        onSelectionChange={(typeId) => setValues((v) => ({ ...v, typeId: typeId || undefined }))}
      />
      <SelectField
        label="Entered in the state file by"
        options={[{ id: '', label: 'Anyone' }, ...owners.map((o) => ({ id: o, label: ownerLabel(o) }))]}
        selectedKey={values.owner ?? ''}
        onSelectionChange={(owner) =>
          setValues((v) => ({ ...v, owner: (owner || undefined) as StateFileOwner | undefined }))
        }
      />
      <div className={styles.filterActions}>
        <Button type="submit" variant="secondary">
          <Search aria-hidden="true" />
          Search
        </Button>
        {(hasFilters(params) || hasFilters(values)) && (
          <Button variant="quiet" onPress={clear}>
            <X aria-hidden="true" />
            Clear
          </Button>
        )}
      </div>
    </form>
  );
}
