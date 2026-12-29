// The property index (Master Property Index, roadmap 1.10): the list with its filters, sort and page in the URL
// (routes.tsx; GET /api/v1/property), and beside it the search by serial or owner-applied number, which is a POST and
// keeps the number in this screen's state only: never the URL, the history entry or the query cache. The index is the
// jurisdiction's for identifiable items; an item that cannot be told apart is its entering agency's only (D6). The
// server decides what is listed.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Plus, RotateCcw, Search, X } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { typedAsName } from '../../components/keyboardKinds';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList } from '../../lists/listSettings';
import {
  PropertyPicklists,
  PropertySort,
  picklistQuery,
  propertyKeys,
  propertyListQuery,
  restoreProperty,
  type PropertyListItem,
  type PropertyListParams,
} from './api';
import { cleanFilters, hasFilters, noFilters, type PropertyFilters, type PropertyListSearch } from './listSearch';
import './notice';
import { looksLikeNumber } from './propertyForm';
import { SerialSearch } from './SerialSearch';
import { itemTitle, serialText } from './display';
import styles from './property.module.css';

export function PropertyListScreen({ params }: { params: PropertyListParams }) {
  const navigate = useNavigate({ from: '/property' });
  const { hidden } = useRecordList('property');
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: page, error, isFetching } = useQuery(propertyListQuery(params));
  const canCreate = hasPermission(user, Permissions.propertyWrite);
  const canRestore = hasPermission(user, Permissions.propertyDelete);

  useEffect(() => {
    document.title = 'Property — Authority Records';
  }, []);

  // The filter form is remounted only when the URL's filters change from outside it (Back, Forward, a link), so it
  // shows the filters of the list they restore; its own Search keeps it mounted and the keyboard focus where it was.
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

  const update = (change: Partial<PropertyListParams>) =>
    void navigate({ search: (prev: PropertyListSearch) => ({ ...prev, ...change }) });

  // From the item page: the item just deleted (notice.ts). Shown once: the history entry's state is cleared, so Back
  // or a reload does not say it again.
  const deletedInState = useRouterState({ select: (s) => s.location.state.propertyDeleted });
  const [deleted, setDeleted] = useState(deletedInState);
  const [restoreError, setRestoreError] = useState<unknown>();
  const [restoring, setRestoring] = useState(false);
  const [restored, setRestored] = useState<number>();
  const deletedRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (deletedInState !== undefined)
      void navigate({ search: (prev: PropertyListSearch) => prev, state: {}, replace: true }).then(() =>
        deletedRef.current?.focus(),
      );
  }, [deletedInState, navigate]);

  const restore = async () => {
    if (!deleted) return;
    setRestoreError(undefined);
    setRestoring(true);
    try {
      const crossReferences = await restoreProperty(deleted.id);
      await queryClient.invalidateQueries({ queryKey: propertyKeys.all });
      if (crossReferences === undefined) {
        // A role that may restore but not read the index (a 204): there is nothing to open, so it is said here.
        setRestored(deleted.recordNumber);
        setDeleted(undefined);
        return;
      }
      await navigate({
        to: '/property/$propertyId',
        params: { propertyId: deleted.id },
        state: { propertyNotice: { kind: 'restored' } },
      });
    } catch (e) {
      setRestoreError(e);
    } finally {
      setRestoring(false);
    }
  };

  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/property/new' }) : undefined,
  });

  const filtered = hasFilters(params);

  return (
    <>
      <PageHeader
        eyebrow="Master Property Index"
        title="Property"
        meta={
          page
            ? `${page.totalCount.toLocaleString()} ${page.totalCount === 1 ? 'item' : 'items'}${filtered ? (page.totalCount === 1 ? ' matches your filters' : ' match your filters') : ''}`
            : 'Items of property and the reports they are on'
        }
        actions={
          canCreate && (
            <Link className={styles.primaryLink} to="/property/new">
              <Plus aria-hidden="true" />
              New item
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
            onDismiss={() => setDeleted(undefined)}
            actions={
              canRestore && (
                <Button isDisabled={restoring} onPress={() => void restore()}>
                  <RotateCcw aria-hidden="true" />
                  Restore it
                </Button>
              )
            }
          >
            Property item No. {deleted.recordNumber} deleted.
          </StatusMessage>
        )}
        {restored !== undefined && (
          <StatusMessage kind="success" dismissible onDismiss={() => setRestored(undefined)}>
            Property item No. {restored} restored.
          </StatusMessage>
        )}
      </div>
      {restoreError !== undefined && (
        <ProblemMessage
          error={restoreError}
          action="Could not restore the item"
          onDismiss={() => setRestoreError(undefined)}
        />
      )}

      <div className={styles.listLayout}>
        <div className={styles.column}>
          <Filters
            key={formKey}
            params={params}
            onApply={(f) => {
              applied.current = filterKey(f);
              update({ ...f, page: 1 });
            }}
          />
          {error ? (
            <ProblemMessage error={error} action="Could not load the property index" />
          ) : (
            <div className={styles.listCard}>
              <DataTable
                label="Property items"
                columns={columns}
                hidden={hidden}
                rows={page?.items ?? []}
                rowKey={(p) => p.id}
                rowHref={(p) => `/app/property/${p.id}`}
                sort={{ key: params.sort, descending: params.desc }}
                onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
                isLoading={isFetching}
                empty={
                  filtered ? (
                    <>
                      No items match your filters.{' '}
                      <Link to="/property" search={{}}>
                        Clear the filters
                      </Link>
                    </>
                  ) : (
                    'No property recorded yet.'
                  )
                }
              />
              {page && (
                <Pager
                  label="Property pages"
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
        <aside className={styles.side} aria-label="Search by number">
          <SerialSearch />
        </aside>
      </div>
    </>
  );
}

// The list's rows carry no lock holder, so a lock shows as "Locked" (the item's page names whose it is).
const columns: DataColumn<PropertyListItem>[] = [
  {
    id: 'description',
    header: 'Item',
    width: 11,
    sortKey: PropertySort.description,
    isRowHeader: true,
    phone: 'title',
    // An item that cannot be told apart is the entering agency's only (D6): said, since it is not in the shared index.
    cell: (p) => (
      <span className={styles.name}>
        {itemTitle(p)}
        {!p.isIdentifiable && <span className={styles.muted}> · your agency only</span>}
      </span>
    ),
  },
  {
    id: 'recordNumber',
    header: 'Record #',
    width: 5.5,
    sortKey: PropertySort.recordNumber,
    cell: (p) => <span className={styles.mono}>{p.recordNumber}</span>,
  },
  { id: 'make', header: 'Make', width: 5, sortKey: PropertySort.make, cell: (p) => p.make || '—' },
  { id: 'model', header: 'Model', width: 7, cell: (p) => p.model || '—' },
  {
    id: 'serial',
    header: 'Serial number',
    width: 8,
    phoneLabel: 'Serial',
    cell: (p) => <span className={styles.mono}>{serialText(p)}</span>,
  },
  {
    id: 'lock',
    header: 'Lock',
    width: 5.5,
    cell: (p) => (p.isLocked ? <LockBadge isYou={false} /> : <span className={styles.muted}>Not locked</span>),
  },
];

function filterKey(p: PropertyFilters) {
  return JSON.stringify([
    p.code || null,
    p.article || null,
    p.make || null,
    p.model || null,
    p.q || null,
    Boolean(p.all),
  ]);
}

/** Filters apply on Search (or Enter), not on every keystroke, so a slow connection is not flooded with requests. */
function Filters({ params, onApply }: { params: PropertyListParams; onApply: (f: PropertyFilters) => void }) {
  const [values, setValues] = useState<PropertyFilters>({
    code: params.code,
    article: params.article,
    make: params.make,
    model: params.model,
    q: params.q,
    all: params.all,
  });
  const [heldBack, setHeldBack] = useState(false);
  // The code filters choose from the agency's picklists (picklist.read); without it they are not offered.
  const user = useCurrentUser();
  const canReadPicklists = hasPermission(user, Permissions.picklistRead);
  const { data: descriptions } = useQuery({
    ...picklistQuery(PropertyPicklists.description),
    enabled: canReadPicklists,
  });
  const { data: articles } = useQuery({ ...picklistQuery(PropertyPicklists.articleType), enabled: canReadPicklists });
  const set = (change: Partial<PropertyFilters>) => setValues((v) => ({ ...v, ...change }));
  const first = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    // The filters go into the address: description text shaped like a serial is held back, and searched with the
    // number search. Make and model are not checked: a model number ("SM-G991U", "WD40EFRX") is shared by every unit
    // made, not a number that tells one item apart, and no rule on its shape tells it from a serial.
    if (looksLikeNumber(values.q)) {
      setHeldBack(true);
      first.current?.focus();
      return;
    }
    setHeldBack(false);
    onApply(cleanFilters(values));
  };
  const clear = () => {
    setValues(noFilters);
    setHeldBack(false);
    onApply(noFilters);
    // Clear disappears once nothing is filtered: put the focus back at the start of the form, not on the page.
    first.current?.focus();
  };
  // Lengths are GetPropertyItemsPageQueryValidator's: a longer value is a 400.
  return (
    <form role="search" aria-label="Filter property" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Description contains"
        type="search"
        inputRef={first}
        value={values.q ?? ''}
        onChange={(q) => set({ q })}
        maxLength={200}
        className={styles.filterWide}
        error={
          heldBack
            ? 'That looks like a serial or owner-applied number. Search numbers with "Search by number", so they stay out of the address.'
            : undefined
        }
      />
      {!canReadPicklists && (
        <p className={`${styles.muted} ${styles.filterWide}`}>
          Your role cannot read the agency's picklists, so the property description and article type filters are not
          offered.
        </p>
      )}
      {canReadPicklists && (
        <SelectField
          label="Property description"
          options={[
            { id: '', label: 'All descriptions' },
            ...(descriptions ?? []).map((d) => ({ id: d.value, label: `${d.value} · ${d.label}` })),
            ...(values.code && descriptions && !descriptions.some((d) => d.value === values.code)
              ? [{ id: values.code, label: values.code }]
              : []),
          ]}
          selectedKey={values.code ?? ''}
          onSelectionChange={(code) => set({ code: code || undefined })}
          className={styles.filterWidePhone}
        />
      )}
      {canReadPicklists && ((articles?.length ?? 0) > 0 || values.article) ? (
        <SelectField
          label="Article type"
          options={[
            { id: '', label: 'All article types' },
            ...(articles ?? []).map((a) => ({ id: a.value, label: `${a.value} · ${a.label}` })),
            ...(values.article && !(articles ?? []).some((a) => a.value === values.article)
              ? [{ id: values.article, label: values.article }]
              : []),
          ]}
          selectedKey={values.article ?? ''}
          onSelectionChange={(article) => set({ article: article || undefined })}
        />
      ) : null}
      <TextField
        {...typedAsName}
        label="Make"
        value={values.make ?? ''}
        onChange={(make) => set({ make })}
        maxLength={50}
      />
      <TextField
        {...typedAsName}
        label="Model"
        value={values.model ?? ''}
        onChange={(model) => set({ model })}
        maxLength={50}
      />
      <CheckboxField
        label="Include your agency's items that cannot be told apart"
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
