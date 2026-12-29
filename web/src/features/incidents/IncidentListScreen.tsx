// The incident list: filters, sort and page live in the URL (routes.tsx), the server filters, sorts and pages
// (GET /api/v1/incidents, as the Blazor IncidentList does since #130), and each row opens the incident.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus, Search, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { SelectField, TextField } from '../../components/fields';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList, type Everything } from '../../lists/listSettings';
import { StartingFilterNote } from '../../lists/StartingFilterNote';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  deletedIncidentListQuery,
  exportIncidentList,
  incidentListQuery,
  IncidentSort,
  type Incident,
  type IncidentListParams,
} from './api';
import type { IncidentListSearch } from './listSearch';
import { describeOfficer, fromRecord, reportingOf } from './officers';
import styles from './incidents.module.css';

const statuses = ['Draft', 'Open', 'Closed', 'Archived', 'Voided'];

export function IncidentListScreen({ params }: { params: IncidentListParams }) {
  const navigate = useNavigate({ from: '/incidents' });
  const { hidden, everything } = useRecordList('incidents');
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const canCreate = hasPermission(user, Permissions.incidentWrite);
  // The deleted list is for incident.delete, as on the classic list; the server refuses it to anyone else.
  const canSeeDeleted = hasPermission(user, Permissions.incidentDelete);
  const canReadArrests = hasPermission(user, Permissions.arrestRead);
  const deleted = Boolean(params.deleted) && canSeeDeleted;
  const current = useQuery({ ...incidentListQuery(params), enabled: !deleted });
  const removed = useQuery({ ...deletedIncidentListQuery(params), enabled: deleted });
  const { data, error, isFetching } = deleted ? removed : current;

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

  const update = (change: Partial<IncidentListParams> & Everything) =>
    void navigate({ search: (prev: IncidentListSearch) => ({ ...prev, ...change }) });

  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/incidents/start' }) : undefined,
  });

  // Times show in the agency's zone and clock; until its settings arrive a time shows as "…", never a guessed zone.
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  const page = data?.page;
  // The server leaves archived reports out unless the status filter asks for them (a status with "arc" or more of
  // "Archived" does), and counts what it left out, so the count is the whole rule. The deleted list is a different
  // list, and a failed load must not leave the last list's count beside its error.
  const hiddenArchived = !deleted && !error ? (current.data?.hiddenArchivedCount ?? 0) : 0;

  const columns: DataColumn<Incident>[] = [
    {
      id: 'incidentNum',
      header: 'Incident #',
      sortKey: IncidentSort.incidentNum,
      isRowHeader: true,
      phone: 'title',
      width: 7.5,
      cell: (i) => <span className={styles.incidentNum}>{i.details.incidentNum || `ID ${i.recordNumber}`}</span>,
    },
    {
      id: 'recordNumber',
      header: 'ID',
      sortKey: IncidentSort.recordNumber,
      width: 4.5,
      cell: (i) => <span className={styles.mono}>{i.recordNumber}</span>,
    },
    {
      id: 'description',
      header: 'Description',
      sortKey: IncidentSort.description,
      // In the table a long description is cut with an ellipsis inside its column (1.23 D16).
      width: 9.5,
      cell: (i) =>
        i.details.description?.trim() ? (
          i.details.description
        ) : (
          // A draft made by pressing Create on an empty form: kept, but not a blank cell.
          <em>No description yet</em>
        ),
    },
    {
      id: 'status',
      header: 'Status',
      width: 5.5,
      sortKey: IncidentSort.status,
      phone: 'badge',
      cell: (i) => <StatusBadge status={i.status} />,
    },
    // A count of a record type the user cannot read is withheld, never shown as zero (rule of 2026-11-26).
    ...(canReadArrests
      ? [
          {
            id: 'arrests',
            header: 'Arrests',
            width: 6,
            sortKey: IncidentSort.arrests,
            align: 'end',
            cell: (i) => i.arrestCount ?? '—',
          } satisfies DataColumn<Incident>,
        ]
      : []),
    {
      id: 'lock',
      header: 'Lock',
      width: 5.5,
      cell: (i) =>
        i.isLocked ? (
          <LockBadge isYou={i.lockedByUserId === user.userId} />
        ) : i.reviewStatus === 'Pending' ? (
          // Roadmap 1.1: a report waiting for supervisor review can't be locked or changed until it is decided.
          <span className={styles.muted}>Waiting for review</span>
        ) : (
          <span className={styles.muted}>Not locked</span>
        ),
    },
    {
      // Post-MVP item 1: the officer who answers for the report, not who typed it in. "Officer" in the table, so the
      // list still fits a tablet; the phone card has room for the whole name.
      id: 'reportingOfficer',
      header: 'Officer',
      width: 10,
      phoneLabel: 'Reporting officer',
      cell: (i) => {
        const reporting = reportingOf(fromRecord(i.officers));
        return reporting ? describeOfficer(reporting) : <span className={styles.muted}>Not named</span>;
      },
    },
    {
      id: 'created',
      header: 'Created',
      width: 11.5,
      sortKey: IncidentSort.created,
      cell: (i) => <span className={styles.when}>{when(i.createdAtUtc)}</span>,
    },
  ];

  return (
    <>
      <PageHeader
        eyebrow="Records"
        title="Incidents"
        meta={
          page ? `${page.totalCount.toLocaleString()} ${deleted ? 'deleted ' : ''}incident reports` : 'Incident reports'
        }
        actions={
          <>
            {/* The list as filtered and sorted now; the deleted list has no export route. */}
            {!deleted && (
              <ExportCsvButton
                user={user}
                readPermission={Permissions.incidentRead}
                exportList={exportIncidentList(params)}
                fallbackName="incidents.csv"
              />
            )}
            {canCreate && (
              <Link className={styles.primaryLink} to="/incidents/start">
                <Plus aria-hidden="true" />
                New incident
                {bindings && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
              </Link>
            )}
          </>
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {canSeeDeleted && (
        <p className={styles.listMode}>
          {deleted ? (
            <>
              Showing deleted reports. Open one to restore it.{' '}
              <Link to="/incidents" search={(prev: IncidentListSearch) => ({ ...prev, deleted: undefined, page: 1 })}>
                Show current reports
              </Link>
            </>
          ) : (
            // Without the status: only drafts are deleted, so one of the current list, a starting filter above all, would hide them.
            <Link
              to="/incidents"
              search={(prev: IncidentListSearch) => ({ ...prev, status: undefined, deleted: true, page: 1 })}
            >
              Show deleted reports
            </Link>
          )}
        </p>
      )}
      <Filters
        key={formKey}
        params={params}
        onApply={(f) => {
          applied.current = filterKey(f);
          update({ ...f, everything: everything(hasFilters(f)), page: 1 });
        }}
      />
      <StartingFilterNote list="incidents" params={params} />
      {hiddenArchived > 0 && (
        <p className={styles.listMode} data-testid="archived-hidden">
          {hiddenArchived.toLocaleString()} archived {hiddenArchived === 1 ? 'report is' : 'reports are'} hidden.{' '}
          <Link to="/incidents" search={(prev: IncidentListSearch) => ({ ...prev, status: 'Archived', page: 1 })}>
            Show archived reports
          </Link>
        </p>
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load incidents" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Incidents"
            columns={columns}
            hidden={hidden}
            rows={page?.items ?? []}
            rowKey={(i) => i.id}
            rowHref={(i) => `/app/incidents/${i.id}`}
            sort={{ key: params.sort, descending: params.desc }}
            onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
            isLoading={isFetching}
            empty={
              hasFilters(params)
                ? 'No incidents match your filters.'
                : deleted
                  ? 'No deleted incidents.'
                  : hiddenArchived > 0
                    ? 'No current incidents.'
                    : 'No incidents yet.'
            }
          />
          {page && (
            <Pager
              label="Incident pages"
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

/** The filters as one value, blank and absent alike, to tell the form's own search from outside navigation. */
function filterKey(p: Pick<IncidentListParams, 'q' | 'status' | 'from' | 'to'>) {
  return JSON.stringify([p.q || null, p.status || null, p.from || null, p.to || null]);
}

function hasFilters(p: FilterValues) {
  return Boolean(p.q || p.status || p.from || p.to);
}

type FilterValues = Pick<IncidentListParams, 'q' | 'status' | 'from' | 'to'>;

/** Filters apply on Search (or Enter), not on every keystroke, so a slow connection is not flooded with requests. */
function Filters({ params, onApply }: { params: IncidentListParams; onApply: (f: FilterValues) => void }) {
  const [values, setValues] = useState<FilterValues>({
    q: params.q,
    status: params.status,
    from: params.from,
    to: params.to,
  });
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply(values);
  };
  const searchBox = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const clear = () => {
    const empty = { q: undefined, status: undefined, from: undefined, to: undefined };
    setValues(empty);
    onApply(empty);
    // Clear disappears once nothing is filtered: put the focus back at the start of the form, not on the page.
    searchBox.current?.focus();
  };
  return (
    <form role="search" aria-label="Filter incidents" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Incident # contains"
        inputRef={searchBox}
        type="search"
        value={values.q ?? ''}
        onChange={(q) => setValues((v) => ({ ...v, q }))}
        className={styles.filterWide}
      />
      <SelectField
        label="Status"
        options={[{ id: '', label: 'All statuses' }, ...statuses.map((s) => ({ id: s, label: s }))]}
        selectedKey={values.status ?? ''}
        onSelectionChange={(status) => setValues((v) => ({ ...v, status: status || undefined }))}
      />
      <TextField
        label="Created from"
        type="date"
        value={values.from ?? ''}
        onChange={(from) => setValues((v) => ({ ...v, from: from || undefined }))}
      />
      <TextField
        label="Created to"
        type="date"
        value={values.to ?? ''}
        onChange={(to) => setValues((v) => ({ ...v, to: to || undefined }))}
      />
      <div className={styles.filterActions}>
        <Button type="submit" variant="secondary">
          <Search aria-hidden="true" />
          Search
        </Button>
        {hasFilters(params) && (
          <Button variant="quiet" onPress={clear}>
            <X aria-hidden="true" />
            Clear
          </Button>
        )}
      </div>
    </form>
  );
}
