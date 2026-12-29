// The vehicle index (Master Vehicle Index, roadmap 1.9): the list with its code filters, model years, sort and page in
// the URL (routes.tsx; GET /api/v1/vehicles) and the model typed kept in the history entry's state, and beside it the
// search by plate or VIN, which is a POST and keeps what is typed in this screen's state only (D21). The index is the
// jurisdiction's for identified vehicles; a vehicle with no VIN, plate or owner-applied number is its entering
// agency's only (D1). The server decides what is listed.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient, useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Plus, RotateCcw, Search, X } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { typedSearchState } from '../../components/typedSearch';
import { typedAsName, typedInCapitals, typedInDigits } from '../../components/keyboardKinds';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList } from '../../lists/listSettings';
import { VehiclePicklists, restoreVehicle, vehicleKeys, vehicleListQuery, type VehicleListParams } from './api';
import { vehicleTypeLabel, vehicleTypes } from './display';
import {
  cleanFilters,
  hasFilters,
  listYears,
  noFilters,
  typedVehicleList,
  yearOf,
  type VehicleFilters,
  type VehicleListSearch,
} from './listSearch';
import './notice';
import { listColumns } from './vehicleColumns';
import { useCodeList } from './VehicleFields';
import { DuplicateReviewPanel, vehicleDuplicateProblem, type VehicleDuplicateProblem } from './VehicleMatches';
import type { DuplicateReview } from './vehicleForm';
import { VehicleSearch } from './VehicleSearch';
import styles from './vehicles.module.css';

export function VehicleListScreen({ params }: { params: VehicleListParams }) {
  const navigate = useNavigate({ from: '/vehicles' });
  const { hidden } = useRecordList('vehicles');
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: page, error, isFetching } = useQuery(vehicleListQuery(params));
  const canCreate = hasPermission(user, Permissions.vehicleWrite);
  const canRestore = hasPermission(user, Permissions.vehicleDelete);

  useEffect(() => {
    document.title = 'Vehicles — Authority Records';
  }, []);

  // The filter form is remounted only when the filters change from outside it (Back, Forward, a link), so it shows
  // the filters of the list they restore; its own Search keeps it mounted and the keyboard focus where it was.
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

  /** A sort or page change: the typed model is kept as it is. */
  const update = (change: Partial<VehicleListParams>) =>
    void navigate({
      search: (prev: VehicleListSearch) => ({ ...prev, ...change }),
      state: typedSearchState(typedVehicleList),
    });

  // From the vehicle page: the vehicle just deleted (notice.ts). Shown once: the history entry's state is cleared, so
  // Back or a reload does not say it again.
  const deletedInState = useRouterState({ select: (s) => s.location.state.vehicleDeleted });
  const [deleted, setDeleted] = useState(deletedInState);
  const [restoreError, setRestoreError] = useState<unknown>();
  const [restoring, setRestoring] = useState(false);
  const [duplicate, setDuplicate] = useState<VehicleDuplicateProblem>();
  const deletedRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (deletedInState !== undefined)
      void navigate({
        search: (prev: VehicleListSearch) => prev,
        state: (prev) => ({ ...typedSearchState(typedVehicleList)(prev), vehicleDeleted: undefined }),
        replace: true,
      }).then(() => deletedRef.current?.focus());
  }, [deletedInState, navigate]);

  // A restore meets the duplicate check as a create does (D10): the review, then the restore again with it.
  const restore = async (review?: DuplicateReview) => {
    if (!deleted) return;
    setRestoreError(undefined);
    setRestoring(true);
    try {
      await restoreVehicle(deleted.id, review ?? {});
      setDuplicate(undefined);
      await queryClient.invalidateQueries({ queryKey: vehicleKeys.all });
      await navigate({
        to: '/vehicles/$vehicleId',
        params: { vehicleId: deleted.id },
        state: { vehicleNotice: { kind: 'restored' } },
      });
    } catch (e) {
      const dup = vehicleDuplicateProblem(e);
      if (dup) setDuplicate(dup);
      else setRestoreError(e);
    } finally {
      setRestoring(false);
    }
  };

  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/vehicles/new' }) : undefined,
  });

  const filtered = hasFilters(params);

  return (
    <>
      <PageHeader
        eyebrow="Master Vehicle Index"
        title="Vehicles"
        meta={
          page
            ? `${page.totalCount.toLocaleString()} ${page.totalCount === 1 ? 'vehicle' : 'vehicles'}${filtered ? (page.totalCount === 1 ? ' matches your filters' : ' match your filters') : ''}`
            : 'Vehicles, their plates, owners and status, and the reports they are on'
        }
        actions={
          canCreate && (
            <Link className={styles.primaryLink} to="/vehicles/new">
              <Plus aria-hidden="true" />
              New vehicle
              {bindings && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
            </Link>
          )
        }
      />

      <div ref={deletedRef} tabIndex={-1}>
        {deleted && (
          <StatusMessage
            kind="success"
            dismissible
            onDismiss={() => {
              setDeleted(undefined);
              setDuplicate(undefined);
            }}
            actions={
              canRestore && (
                <Button isDisabled={restoring} onPress={() => void restore()}>
                  <RotateCcw aria-hidden="true" />
                  Restore it
                </Button>
              )
            }
          >
            Vehicle No. {deleted.recordNumber} deleted.
          </StatusMessage>
        )}
      </div>
      {restoreError !== undefined && (
        <ProblemMessage
          error={restoreError}
          action="Could not restore the vehicle"
          onDismiss={() => setRestoreError(undefined)}
        />
      )}
      {deleted && duplicate && (
        <DuplicateReviewPanel
          problem={duplicate}
          isSending={restoring}
          what="restoring"
          confirmLabel="Restore anyway"
          onConfirm={(review) => void restore(review)}
        />
      )}

      <div className={styles.listLayout}>
        <div className={styles.column}>
          <Filters
            key={formKey}
            params={params}
            onApply={(f) => {
              applied.current = filterKey(f);
              const { model, ...coded } = f;
              void navigate({
                search: (prev: VehicleListSearch) => ({ ...prev, ...coded, page: 1 }),
                // The model is typed text: it goes in the history entry's state, never the address (#342).
                state: typedSearchState(typedVehicleList, model ? { model } : {}),
              });
            }}
          />
          {error ? (
            <ProblemMessage error={error} action="Could not load the vehicle index" />
          ) : (
            <div className={styles.listCard}>
              <DataTable
                label="Vehicles"
                columns={listColumns}
                hidden={hidden}
                rows={page?.items ?? []}
                rowKey={(v) => v.id}
                rowHref={(v) => `/app/vehicles/${v.id}`}
                sort={{ key: params.sort, descending: params.desc }}
                onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
                isLoading={isFetching}
                empty={
                  filtered ? (
                    <>
                      No vehicles match your filters.{' '}
                      <Link to="/vehicles" search={{}} state={typedSearchState(typedVehicleList, {})}>
                        Clear the filters
                      </Link>
                    </>
                  ) : (
                    'No vehicles recorded yet.'
                  )
                }
              />
              {page && (
                <Pager
                  label="Vehicle pages"
                  page={page.pageNumber}
                  pageSize={page.pageSize}
                  totalCount={page.totalCount}
                  onPageChange={(p) => update({ page: p })}
                  onPageSizeChange={(size) => update({ size, page: 1 })}
                />
              )}
            </div>
          )}
        </div>
        <aside className={styles.side} aria-label="Search by plate or VIN">
          <VehicleSearch />
        </aside>
      </div>
    </>
  );
}

function filterKey(p: VehicleFilters) {
  return JSON.stringify([
    p.make || null,
    p.style || null,
    p.color || null,
    p.type || null,
    p.yearFrom ?? null,
    p.yearTo ?? null,
    Boolean(p.all),
    p.model || null,
  ]);
}

/** A code filter: the agency's picklist, or the code typed where it has loaded none of the table. */
function CodeFilter({
  label,
  picklist,
  value,
  onChange,
  showCode = true,
  typedHint,
}: {
  label: string;
  picklist: string;
  value: string | undefined;
  onChange: (code: string | undefined) => void;
  showCode?: boolean;
  typedHint: string;
}) {
  const { items, typed } = useCodeList(picklist);
  if (typed)
    return (
      <TextField
        label={label}
        value={value ?? ''}
        onChange={(v) => onChange(v.toUpperCase() || undefined)}
        {...typedInCapitals}
        maxLength={10}
        mono
        autoComplete="off"
        description={typedHint}
      />
    );
  return (
    <SelectField
      label={label}
      options={[
        { id: '', label: 'Any' },
        ...(items ?? []).map((i) => ({ id: i.value, label: showCode ? `${i.value} · ${i.label}` : i.label })),
        ...(value && items && !items.some((i) => i.value === value) ? [{ id: value, label: value }] : []),
      ]}
      selectedKey={value ?? ''}
      onSelectionChange={(code) => onChange(code || undefined)}
    />
  );
}

const yearMessage = `A model year has four digits, from ${listYears.min} to ${listYears.max}.`;

/** Filters apply on Search (or Enter), not on every keystroke, so a slow connection is not flooded with requests. */
function Filters({ params, onApply }: { params: VehicleListParams; onApply: (f: VehicleFilters) => void }) {
  const [values, setValues] = useState<VehicleFilters>({
    make: params.make,
    style: params.style,
    color: params.color,
    type: params.type,
    yearFrom: params.yearFrom,
    yearTo: params.yearTo,
    all: params.all,
    model: params.model,
  });
  const [years, setYears] = useState({
    from: params.yearFrom ? String(params.yearFrom) : '',
    to: params.yearTo ? String(params.yearTo) : '',
  });
  const [yearError, setYearError] = useState<{ from?: string; to?: string }>({});
  const types = useCodeList(VehiclePicklists.type);
  const set = (change: Partial<VehicleFilters>) => setValues((v) => ({ ...v, ...change }));
  const first = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const from = years.from.trim() ? yearOf(years.from) : undefined;
    const to = years.to.trim() ? yearOf(years.to) : undefined;
    const errors = {
      from: years.from.trim() && from === undefined ? yearMessage : undefined,
      to:
        years.to.trim() && to === undefined
          ? yearMessage
          : from !== undefined && to !== undefined && to < from
            ? 'The last year cannot be before the first.'
            : undefined,
    };
    setYearError(errors);
    if (errors.from || errors.to) return;
    onApply(cleanFilters({ ...values, yearFrom: from, yearTo: to }));
  };
  const clear = () => {
    setValues(noFilters);
    setYears({ from: '', to: '' });
    setYearError({});
    onApply(noFilters);
    // Clear disappears once nothing is filtered: put the focus back at the start of the form, not on the page.
    first.current?.focus();
  };
  // Lengths are GetVehiclesPageQueryValidator's: a longer value is a 400.
  return (
    <form role="search" aria-label="Filter vehicles" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Model contains"
        {...typedAsName}
        type="search"
        inputRef={first}
        value={values.model ?? ''}
        onChange={(model) => set({ model })}
        maxLength={50}
        description="Not kept in the address."
        help="Search a VIN or plate with the search beside the list."
      />
      <CodeFilter
        label="Make"
        picklist={VehiclePicklists.make}
        value={values.make}
        onChange={(make) => set({ make })}
        typedHint="The NCIC make code (VMA)."
      />
      <CodeFilter
        label="Style"
        picklist={VehiclePicklists.style}
        value={values.style}
        onChange={(style) => set({ style })}
        typedHint="The NCIC style code (VST)."
      />
      <CodeFilter
        label="Color"
        picklist={VehiclePicklists.color}
        value={values.color}
        onChange={(color) => set({ color })}
        showCode={false}
        typedHint="The NCIC color code (VCO): the first or second color."
      />
      <SelectField
        label="Vehicle type"
        options={[
          { id: '', label: 'Any' },
          ...vehicleTypes.map((t) => ({
            id: t,
            label: vehicleTypeLabel(t, types.items?.find((i) => i.value === t)?.label),
          })),
        ]}
        selectedKey={values.type ?? ''}
        onSelectionChange={(type) => set({ type: type || undefined })}
      />
      <TextField
        label="Model year from"
        {...typedInDigits}
        value={years.from}
        onChange={(from) => setYears((y) => ({ ...y, from }))}
        maxLength={4}
        autoComplete="off"
        error={yearError.from}
      />
      <TextField
        label="Model year to"
        {...typedInDigits}
        value={years.to}
        onChange={(to) => setYears((y) => ({ ...y, to }))}
        maxLength={4}
        autoComplete="off"
        error={yearError.to}
      />
      <CheckboxField
        label="Include your agency's vehicles with no VIN, plate or owner-applied number"
        isSelected={Boolean(values.all)}
        onChange={(all) => set({ all })}
        className={styles.filterWide}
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
