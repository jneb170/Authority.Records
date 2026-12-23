// The field contact list (Documents/specs/1.17-field-interviews.md, "PR 8a: the stop screens"): newest first, the
// server's only order. A row names one person, the first on the contact, and never says there are others (D9). "Waiting for a
// review" is how a reviewer finds what to review until the queue has its own screen (PR 8b).
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus, Search, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList, type Everything } from '../../lists/listSettings';
import { StartingFilterNote } from '../../lists/StartingFilterNote';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  fieldContactListQuery,
  fieldContactOptionsQuery,
  type FieldContactKind,
  type FieldContactListItem,
  type FieldContactListParams,
  type FieldContactOptions,
  type FieldContactStatus,
} from './api';
import { kindLabel, kinds, roleLabel, standing } from './labels';
import { toSearch } from './listSearch';
import styles from './field-contacts.module.css';

/** The one person a row names, by what they were to the contact. */
function RowPerson({
  person,
  options,
}: {
  person: FieldContactListItem['person'];
  options: FieldContactOptions | undefined;
}) {
  if (!person) return <span className={styles.muted}>Vehicle only</span>;
  return (
    <>
      {person.name ?? 'Unidentified'} <span className={styles.muted}>{roleLabel(options, person.role)}</span>
    </>
  );
}

export function contactColumns(
  options: FieldContactOptions | undefined,
  when: (at: string) => string,
): DataColumn<FieldContactListItem>[] {
  return [
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 6,
      isRowHeader: true,
      phone: 'title',
      cell: (c) => <span className={styles.mono}>{c.recordNumber}</span>,
    },
    { id: 'when', header: 'When', width: 11.5, cell: (c) => when(c.contactedAt) },
    { id: 'kind', header: 'Kind', width: 9, cell: (c) => kindLabel(c.kind) },
    {
      id: 'reason',
      header: 'Reason',
      width: 9,
      cell: (c) => c.reason ?? <span className={styles.muted}>Not given</span>,
    },
    { id: 'person', header: 'Person', width: 11, cell: (c) => <RowPerson person={c.person} options={options} /> },
    {
      id: 'place',
      header: 'Place',
      width: 10,
      cell: (c) => c.place ?? <span className={styles.muted}>Not shown</span>,
    },
    {
      id: 'officer',
      header: 'Officer',
      width: 8,
      cell: (c) => c.officer ?? <span className={styles.muted}>Not named</span>,
    },
    {
      id: 'status',
      header: 'Status',
      width: 8,
      phone: 'badge',
      cell: (c) => <StatusBadge status={standing(c)} />,
    },
  ];
}

export function FieldContactListScreen({ params }: { params: FieldContactListParams }) {
  const navigate = useNavigate({ from: '/field-contacts' });
  const { hidden, everything } = useRecordList('field-contacts');
  const user = useCurrentUser();
  const { data: settings } = useAgencySettings();
  const { data: page, error, isFetching } = useQuery(fieldContactListQuery(params, user.userId));
  const { data: options, error: optionsError } = useQuery(fieldContactOptionsQuery());
  // As the new contact's route.
  const canCreate = hasPermission(user, Permissions.fieldContactWrite) && hasPermission(user, Permissions.locationRead);
  const bindings = useShortcuts({ new: canCreate ? () => void navigate({ to: '/field-contacts/new' }) : undefined });

  useEffect(() => {
    document.title = 'Field contacts — Authority Records';
  }, []);

  // The filter form is remounted only when the filters change from outside it (Back, Forward, a link): its own Search
  // keeps it mounted, and the keyboard focus where it was.
  const filtersJson = filterKey(params);
  const applied = useRef<string | null>(null);
  const [formKey, setFormKey] = useState(0);
  const seen = useRef(filtersJson);
  useEffect(() => {
    if (filtersJson === seen.current) return;
    seen.current = filtersJson;
    if (filtersJson !== applied.current) setFormKey((k) => k + 1);
    applied.current = null;
  }, [filtersJson]);

  const update = (change: Partial<FieldContactListParams> & Everything) =>
    void navigate({ search: toSearch({ ...params, ...change }) });
  const when = (at: string) =>
    settings ? formatInstant(utcInstant(at), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  const total = page?.totalCount;

  return (
    <>
      <PageHeader
        eyebrow="Records"
        title="Field contacts"
        meta={total !== undefined ? `${total.toLocaleString()} contacts` : 'Stops, detentions and other contacts'}
        actions={
          canCreate && (
            <Link className={styles.primaryLink} to="/field-contacts/new">
              <Plus aria-hidden="true" />
              New contact
              {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
            </Link>
          )
        }
      />
      {optionsError && <ProblemMessage error={optionsError} action="Could not load the filters' lists" />}
      <Filters
        key={formKey}
        params={params}
        options={options}
        maySeeDeleted={hasPermission(user, Permissions.fieldContactDelete)}
        onApply={(f) => {
          applied.current = filterKey(f);
          update({ ...f, everything: everything(hasFilters(f)), page: 1 });
        }}
      />
      <StartingFilterNote list="field-contacts" params={params} />
      {error ? (
        <ProblemMessage error={error} action="Could not load the field contacts" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Field contacts"
            columns={contactColumns(options, when)}
            hidden={hidden}
            rows={page?.items ?? []}
            rowKey={(c) => c.id}
            rowHref={(c) => `/app/field-contacts/${c.id}`}
            isLoading={isFetching}
            empty={
              hasFilters(params)
                ? 'No field contacts match your filters. Adjust or clear them to see more.'
                : 'No field contacts are recorded yet.'
            }
          />
          {page && (
            <Pager
              label="Field contact pages"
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

type FilterValues = Omit<FieldContactListParams, 'page' | 'size'>;
const noFilters: FilterValues = {
  kind: undefined,
  reasonId: undefined,
  stopReason: undefined,
  status: undefined,
  waiting: false,
  mine: false,
  noStopData: false,
  from: undefined,
  to: undefined,
  deleted: false,
};

/** The filters as one value, blank and absent alike, to tell the form's own search from outside navigation. */
const filterKey = (p: FilterValues) =>
  JSON.stringify((Object.keys(noFilters) as (keyof FilterValues)[]).map((k) => p[k] || null));
const hasFilters = (p: FilterValues) => filterKey(p) !== filterKey(noFilters);

/** Every filter applies on Search. */
function Filters({
  params,
  options,
  maySeeDeleted,
  onApply,
}: {
  params: FieldContactListParams;
  options: FieldContactOptions | undefined;
  maySeeDeleted: boolean;
  onApply: (f: FilterValues) => void;
}) {
  const [values, setValues] = useState<FilterValues>(() => {
    const { kind, reasonId, stopReason, status, waiting, mine, noStopData, from, to, deleted } = params;
    return { kind, reasonId, stopReason, status, waiting, mine, noStopData, from, to, deleted };
  });
  const set = (change: Partial<FilterValues>) => setValues((v) => ({ ...v, ...change }));
  const form = useRef<HTMLFormElement>(null);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply(values);
  };
  const clear = () => {
    setValues(noFilters);
    onApply(noFilters);
    // Clear disappears once nothing is filtered: the focus goes back to the start of the form, not to the page.
    form.current?.querySelector<HTMLElement>('button, input')?.focus();
  };
  // A stop with stop data is found by the stop's own reason, never by the agency's list of reasons.
  const stopReasons = options?.stopData?.reasons ?? [];
  return (
    <form ref={form} role="search" aria-label="Filter field contacts" className={styles.filters} onSubmit={submit}>
      <SelectField
        label="Kind"
        options={[{ id: '', label: 'Any kind' }, ...kinds.map((k) => ({ id: k.id, label: k.label }))]}
        selectedKey={values.kind ?? ''}
        onSelectionChange={(k) => set({ kind: (k || undefined) as FieldContactKind | undefined })}
      />
      <SelectField
        label="Reason for the contact"
        options={[
          { id: '', label: 'Any reason' },
          ...(options?.reasons ?? []).map((r) => ({ id: r.id, label: r.label })),
        ]}
        selectedKey={values.reasonId ?? ''}
        onSelectionChange={(k) => set({ reasonId: k || undefined })}
      />
      {stopReasons.length > 0 && (
        <SelectField
          label="Reason for the stop"
          options={[{ id: '', label: 'Any reason' }, ...stopReasons.map((r) => ({ id: r.code, label: r.label }))]}
          selectedKey={values.stopReason ?? ''}
          onSelectionChange={(k) => set({ stopReason: k || undefined })}
        />
      )}
      <SelectField
        label="Status"
        options={[
          { id: '', label: 'Any status' },
          { id: 'Draft', label: 'Draft' },
          { id: 'Submitted', label: 'Submitted' },
        ]}
        selectedKey={values.status ?? ''}
        onSelectionChange={(k) => set({ status: (k || undefined) as FieldContactStatus | undefined })}
      />
      <TextField label="From" type="date" value={values.from ?? ''} onChange={(v) => set({ from: v || undefined })} />
      <TextField label="To" type="date" value={values.to ?? ''} onChange={(v) => set({ to: v || undefined })} />
      <CheckboxField
        label="Waiting for a review"
        isSelected={values.waiting}
        onChange={(waiting) => set({ waiting })}
      />
      <CheckboxField label="Reported by me" isSelected={values.mine} onChange={(mine) => set({ mine })} />
      {options?.stopData && (
        <CheckboxField
          label="Stops without stop data"
          isSelected={values.noStopData}
          onChange={(noStopData) => set({ noStopData })}
        />
      )}
      {maySeeDeleted && (
        <CheckboxField label="Deleted contacts" isSelected={values.deleted} onChange={(deleted) => set({ deleted })} />
      )}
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
