// The records request queue (Documents/specs/1.19-records-release.md, D9 and "UI"): the log's default view, every
// request not closed by its earliest date still to be met, Overdue and Due soon marked, today taken on the server in
// the agency's zone. The filters and page live in the URL (listSearch.ts): all are codes, none is typed text, and the
// requester's details are never in the list. Each row opens the request.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus, Receipt, Search, X } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { CheckboxField, SelectField } from '../../components/fields';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { formatWallDate } from '../../time/wallClock';
import { MonthPaymentsDialog } from './MonthPaymentsDialog';
import { releaseListQuery, type ReleaseListParams, type ReleaseRequestListItem, type StatusChoice } from './api';
import { FlagBadge, RequestStatusBadge } from './ReleaseBadges';
import { dueChoices, nextDateLabel, statusChoices, type DueWindow } from './labels';
import { hasFilters } from './listSearch';
import styles from './release.module.css';

const statusOptions: { id: StatusChoice; label: string }[] = [
  { id: 'NotClosed', label: 'Not closed' },
  ...statusChoices,
  { id: 'All', label: 'Any status' },
];

/** "2 business days left", "Due today", "3 business days overdue". */
export function daysLeftText(days: number | null | undefined): string | undefined {
  if (days === null || days === undefined) return undefined;
  if (days === 0) return 'Due today';
  const n = Math.abs(days);
  const unit = n === 1 ? 'business day' : 'business days';
  return days > 0 ? `${n} ${unit} left` : `${n} ${unit} overdue`;
}

export function ReleaseQueueScreen({ params }: { params: ReleaseListParams }) {
  const navigate = useNavigate({ from: '/release' });
  const user = useCurrentUser();
  const { data: page, error, isFetching } = useQuery(releaseListQuery(params, user.userId));
  const [monthly, setMonthly] = useState(false);
  const canLog = hasPermission(user, Permissions.releaseWrite);
  const bindings = useShortcuts({ new: canLog ? () => void navigate({ to: '/release/new' }) : undefined });

  useEffect(() => {
    document.title = 'Records requests — Authority Records';
  }, []);

  // The filter form is remounted only when the filters change from outside it (Back, Forward, a link), so the keyboard
  // focus stays where it was after its own Search (IncidentListScreen's formKey).
  const filtersJson = JSON.stringify([params.status, params.due, params.mine]);
  const applied = useRef<string | null>(null);
  const [formKey, setFormKey] = useState(0);
  const seen = useRef(filtersJson);
  useEffect(() => {
    if (filtersJson === seen.current) return;
    seen.current = filtersJson;
    if (filtersJson !== applied.current) setFormKey((k) => k + 1);
    applied.current = null;
  }, [filtersJson]);

  const update = (change: Partial<ReleaseListParams>) =>
    void navigate({ search: (prev: Partial<ReleaseListParams>) => ({ ...prev, ...change }) });

  const columns: DataColumn<ReleaseRequestListItem>[] = [
    {
      id: 'number',
      header: 'Request #',
      width: 8.5,
      isRowHeader: true,
      phone: 'title',
      cell: (r) => <span className={styles.mono}>{r.number}</span>,
    },
    {
      id: 'next',
      header: 'Next date',
      width: 7,
      cell: (r) =>
        r.nextDate ? (
          <>
            {formatWallDate(r.nextDate)}
            <span className={styles.citation}>{nextDateLabel(r.nextDateKind)}</span>
          </>
        ) : (
          <span className={styles.muted}>Nothing due</span>
        ),
    },
    {
      id: 'left',
      header: 'Time left',
      width: 9.5,
      cell: (r) => daysLeftText(r.businessDaysLeft) ?? <span className={styles.muted}>Nothing due</span>,
    },
    {
      id: 'flag',
      header: 'Flag',
      width: 7.5,
      phone: 'badge',
      cell: (r) => (
        <span className={styles.badges}>
          <FlagBadge flag={r.flag} />
          {(r.lettersNotSent ?? 0) > 0 && (
            <span className={`${styles.badge} ${styles.danger}`}>
              {r.lettersNotSent === 1 ? 'Letter not sent' : `${r.lettersNotSent} letters not sent`}
            </span>
          )}
        </span>
      ),
    },
    {
      id: 'status',
      header: 'Status',
      width: 7,
      cell: (r) => <RequestStatusBadge status={r.status} label={r.statusLabel} />,
    },
    { id: 'received', header: 'Received', width: 6.5, cell: (r) => formatWallDate(r.receivedOn) },
    {
      id: 'assigned',
      header: 'Assigned to',
      width: 8,
      cell: (r) =>
        r.assignedToUserId ? (
          (r.assignedToName ?? 'A user with no name set')
        ) : (
          <span className={styles.muted}>Nobody</span>
        ),
    },
  ];

  const total = page?.totalCount;
  return (
    <>
      <PageHeader
        eyebrow="Records release"
        title="Records requests"
        meta={total !== undefined ? `${total.toLocaleString()} requests` : 'Public information requests'}
        actions={
          <>
            {hasPermission(user, Permissions.recordsExport) && (
              <Button onPress={() => setMonthly(true)}>
                <Receipt aria-hidden="true" />A month&apos;s payments
              </Button>
            )}
            {canLog && (
              <Link className={styles.primaryLink} to="/release/new">
                <Plus aria-hidden="true" />
                Log a request
                {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
              </Link>
            )}
          </>
        }
      />
      {monthly && <MonthPaymentsDialog onClose={() => setMonthly(false)} />}
      <p className={styles.note}>
        Each request counts to the earliest date still to be met, on the agency&apos;s business-day calendar. The
        requester&apos;s details are on the request itself, never in this list.
      </p>
      <Filters
        key={formKey}
        params={params}
        onApply={(f) => {
          applied.current = JSON.stringify([f.status, f.due, f.mine]);
          update({ ...f, page: 1 });
        }}
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load the requests" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Records requests"
            columns={columns}
            rows={page?.items ?? []}
            rowKey={(r) => r.id}
            rowHref={(r) => `/app/release/${r.id}`}
            isLoading={isFetching}
            empty={
              hasFilters(params)
                ? 'No requests match your filters. Adjust or clear them to see more.'
                : 'No open requests. Log one when it arrives.'
            }
          />
          {page && (
            <Pager
              label="Request pages"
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

type FilterValues = Pick<ReleaseListParams, 'status' | 'due' | 'mine'>;

function Filters({ params, onApply }: { params: ReleaseListParams; onApply: (f: FilterValues) => void }) {
  const [values, setValues] = useState<FilterValues>({ status: params.status, due: params.due, mine: params.mine });
  const first = useRef<HTMLButtonElement>(null);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply(values);
  };
  const clear = () => {
    const empty: FilterValues = { status: 'NotClosed', due: 'All', mine: false };
    setValues(empty);
    onApply(empty);
    // Clear disappears once nothing is filtered: the focus goes back to the start of the form.
    first.current?.focus();
  };
  return (
    <form role="search" aria-label="Filter requests" className={styles.filters} onSubmit={submit}>
      <SelectField
        label="Status"
        id="release-filter-status"
        options={statusOptions}
        selectedKey={values.status}
        onSelectionChange={(status) => setValues((v) => ({ ...v, status: (status || 'NotClosed') as StatusChoice }))}
      />
      <SelectField
        label="Due"
        options={dueChoices}
        selectedKey={values.due}
        onSelectionChange={(due) => setValues((v) => ({ ...v, due: (due || 'All') as DueWindow }))}
      />
      <CheckboxField
        label="Assigned to me"
        isSelected={values.mine}
        onChange={(mine) => setValues((v) => ({ ...v, mine }))}
      />
      <div className={styles.filterActions}>
        <Button type="submit" variant="secondary" ref={first}>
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
