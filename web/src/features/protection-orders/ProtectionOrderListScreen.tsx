// The protection order list: filters, sort and page live in the URL (listSearch.ts), the server filters by status on
// the agency's today, sorts and pages (GET /api/v1/protection-orders), and each row opens the order
// (Documents/specs/1.18-protection-orders.md, "Screens"). Nothing about a person is searched here: find the person in
// the name index, whose profile lists their orders.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus, Search, X } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SelectField, TextField } from '../../components/fields';
import { useRecordList, type Everything } from '../../lists/listSettings';
import { StartingFilterNote } from '../../lists/StartingFilterNote';
import {
  ProtectionOrderSort,
  protectionOrderListQuery,
  type NameSummary,
  type ProtectionOrderListItem,
  type ProtectionOrderListParams,
} from './api';
import { OrderStatus } from './OrderStatus';
import { expiryText, serviceLabel, sourceLabel, sources, statusFilters } from './labels';
import styles from './protectionOrders.module.css';

export function ProtectionOrderListScreen({ params }: { params: ProtectionOrderListParams }) {
  const navigate = useNavigate({ from: '/protection-orders' });
  const { hidden, everything } = useRecordList('protection-orders');
  const { data: page, error, isFetching } = useQuery(protectionOrderListQuery(params));
  const items = page?.items ?? [];
  const user = useCurrentUser();
  // As the new order's route: write, and name.read for its parties.
  const canCreate = hasPermission(user, Permissions.protectionOrderWrite) && hasPermission(user, Permissions.nameRead);
  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/protection-orders/new' }) : undefined,
  });

  useEffect(() => {
    document.title = 'Protection orders — Authority Records';
  }, []);

  // The filter form is remounted only when the URL's filters change from outside it (Back, Forward, a link), so it shows
  // the filters of the list they restore; its own Search keeps it mounted, and the keyboard focus stays where it was.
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

  const update = (change: Partial<ProtectionOrderListParams> & Everything) =>
    void navigate({ search: (prev: Partial<ProtectionOrderListParams>) => ({ ...prev, ...change }) });

  const columns: DataColumn<ProtectionOrderListItem>[] = [
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 6,
      sortKey: ProtectionOrderSort.recordNumber,
      isRowHeader: true,
      phone: 'title',
      cell: (o) => <span className={styles.mono}>{o.recordNumber}</span>,
    },
    {
      id: 'type',
      header: 'Type',
      width: 7.5,
      cell: (o) => o.typeLabel ?? <span className={styles.muted}>Type not found</span>,
    },
    { id: 'restrained', header: 'Restrained person', width: 9, cell: (o) => personText(o.restrainedPerson) },
    {
      id: 'protected',
      header: 'Protected',
      width: 8.5,
      cell: (o) =>
        o.protectedPersons.map((p) => personText(p)).join('; ') || <span className={styles.muted}>None</span>,
    },
    {
      id: 'status',
      wraps: true,
      header: 'Status',
      width: 9,
      phone: 'badge',
      cell: (o) => <OrderStatus status={o.status} inForce={o.inForce} expiringSoon={o.expiringSoon} />,
    },
    {
      id: 'expires',
      header: 'Expires',
      width: 8.5,
      sortKey: ProtectionOrderSort.expires,
      cell: (o) => expiryText(o.expiryKind, o.expiresOn, null),
    },
    { id: 'issued', header: 'Issued', width: 6.5, sortKey: ProtectionOrderSort.issued, cell: (o) => o.issuedOn },
    { id: 'service', header: 'Service', width: 9, cell: (o) => serviceLabel(o.serviceState) },
  ];

  const total = page?.totalCount;
  return (
    <>
      <PageHeader
        eyebrow="Records"
        title="Protection orders"
        meta={total !== undefined ? `${total.toLocaleString()} protection orders` : 'Protection orders'}
        actions={
          canCreate && (
            <Link className={styles.primaryLink} to="/protection-orders/new">
              <Plus aria-hidden="true" />
              New protection order
              {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
            </Link>
          )
        }
      />
      <p className={styles.note}>
        Per this agency's records. Confirm an order in your state's system or NCIC, or with the issuing court, before
        acting on it.
      </p>
      <Filters
        key={formKey}
        params={params}
        onApply={(f) => {
          applied.current = filterKey(f);
          update({ ...f, everything: everything(hasFilters(f)), page: 1 });
        }}
      />
      <StartingFilterNote list="protection-orders" params={params} />
      {error ? (
        <ProblemMessage error={error} action="Could not load protection orders" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Protection orders"
            columns={columns}
            hidden={hidden}
            rows={items}
            rowKey={(o) => o.id}
            rowHref={(o) => `/app/protection-orders/${o.id}`}
            sort={{ key: params.sort, descending: params.desc }}
            onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
            isLoading={isFetching}
            empty={
              hasFilters(params)
                ? 'No protection orders match your filters. Adjust or clear them to see more.'
                : 'No protection orders recorded.'
            }
          />
          {page && (
            <Pager
              label="Protection order pages"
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

/** A party as a list shows them: their name, or their name record's number when the caller may not read names. */
export function personText(p: NameSummary | null | undefined): string {
  if (!p) return 'Not recorded';
  if (p.displayName) return p.displayName;
  return p.nameRecordNumber ? `Name #${p.nameRecordNumber}` : 'Name withheld';
}

type FilterValues = Pick<ProtectionOrderListParams, 'q' | 'status' | 'served' | 'source'>;

/** The filters as one value, blank and absent alike, to tell the form's own search from outside navigation. */
function filterKey(p: FilterValues) {
  return JSON.stringify([p.q || null, p.status ?? null, p.served ?? null, p.source ?? null]);
}

function hasFilters(p: FilterValues) {
  return Boolean(p.q || p.status || p.served !== undefined || p.source);
}

const servedOptions = [
  { id: '', label: 'Any service' },
  { id: 'false', label: 'Not served' },
  { id: 'true', label: 'Served' },
];

/** Every filter applies on Search (or Enter in the text box). */
function Filters({ params, onApply }: { params: ProtectionOrderListParams; onApply: (f: FilterValues) => void }) {
  const [values, setValues] = useState<FilterValues>({
    q: params.q,
    status: params.status,
    served: params.served,
    source: params.source,
  });
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply({ ...values, q: values.q?.trim() || undefined });
  };
  const searchBox = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const clear = () => {
    const empty = { q: undefined, status: undefined, served: undefined, source: undefined };
    setValues(empty);
    onApply(empty);
    // Clear disappears once nothing is filtered: put the focus back at the start of the form, not on the page.
    searchBox.current?.focus();
  };
  return (
    <form role="search" aria-label="Filter protection orders" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Record # or court case #"
        inputRef={searchBox}
        type="search"
        value={values.q ?? ''}
        onChange={(q) => setValues((v) => ({ ...v, q: q || undefined }))}
        // The court case number's column width (ProtectionOrder.CourtCaseNumberMaxLength).
        maxLength={50}
        autoComplete="off"
      />
      <SelectField
        label="Status"
        options={[{ id: '', label: 'Any status' }, ...statusFilters]}
        selectedKey={values.status ?? ''}
        onSelectionChange={(status) =>
          setValues((v) => ({ ...v, status: (status || undefined) as FilterValues['status'] }))
        }
      />
      <SelectField
        label="Service"
        options={servedOptions}
        selectedKey={values.served === undefined ? '' : String(values.served)}
        onSelectionChange={(served) =>
          setValues((v) => ({ ...v, served: served === '' ? undefined : served === 'true' }))
        }
      />
      <SelectField
        label="Received from"
        options={[{ id: '', label: 'Anyone' }, ...sources.map((s) => ({ id: s, label: sourceLabel(s) }))]}
        selectedKey={values.source ?? ''}
        onSelectionChange={(source) =>
          setValues((v) => ({ ...v, source: (source || undefined) as FilterValues['source'] }))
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
