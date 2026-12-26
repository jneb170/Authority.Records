// The Locations list (Master Location Index): the filters by a code (kind, state, area), the sort and the page live in the URL and the typed
// filters in the history entry's state (routes.tsx, listSearch.ts); the server filters, sorts and pages
// (POST /api/v1/locations/search, as the Blazor LocationList does since #130), and each row opens the location. The index is the jurisdiction's, shared by its agencies (#118); the server decides what is listed.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus, Undo2 } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { LockBadge } from '../../components/LockBadge';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { takeDeletedNotice } from './notices';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { typedSearchState } from '../../components/typedSearch';
import { useRecordList } from '../../lists/listSettings';
import { Filters, filterKeys, hasFilters } from './LocationFilters';
import { locationTypedKeys, typedLocationList, type LocationTypedSearch } from './listSearch';
import {
  LocationSort,
  displayNamesQuery,
  exportLocationList,
  isLocation,
  locationKeys,
  restoreLocation,
  locationListQuery,
  type Location,
  type LocationListParams,
} from './api';
import { streetLine } from './address';
import { VerifiedMark, isVerified } from './PlaceFacts';
import styles from './locations.module.css';

export function LocationListScreen({ params }: { params: LocationListParams }) {
  const navigate = useNavigate({ from: '/locations' });
  const { hidden } = useRecordList('locations');
  const user = useCurrentUser();
  const { data: page, error, isFetching } = useQuery(locationListQuery(params));
  const canCreate = hasPermission(user, Permissions.locationWrite);
  // Who holds each lock on this page, by name (records.read), as the classic list shows it.
  const lockHolders = (page?.items ?? []).filter((l) => l.isLocked && l.lockedByUserId).map((l) => l.lockedByUserId);
  const { data: holders } = useQuery({
    ...displayNamesQuery(lockHolders),
    // Spreading the query's own `enabled` away would ask for no ids on every page without a lock.
    enabled: hasPermission(user, Permissions.recordsRead) && lockHolders.length > 0,
  });

  useEffect(() => {
    document.title = 'Locations — Authority Records';
  }, []);

  /** A change of the list: the typed filters into the history entry's state, the rest into the URL. */
  const update = (change: { [K in keyof LocationListParams]?: LocationListParams[K] | undefined }) => {
    const isTyped = ([k]: [string, unknown]) => (locationTypedKeys as string[]).includes(k);
    const typedChange = Object.fromEntries(Object.entries(change).filter(isTyped)) as LocationTypedSearch;
    const inAddress = Object.fromEntries(
      Object.entries(change).filter((e) => !isTyped(e)),
    ) as Partial<LocationListParams>;
    const { q, city, zip, place, from, to, cross, near, within } = params;
    const typed: LocationTypedSearch = { q, city, zip, place, from, to, cross, near, within };
    void navigate({
      search: (prev: Partial<LocationListParams>) => ({ ...prev, ...inAddress }),
      // A change with no typed field (the state, a sort, a page) keeps the typed search as it is.
      state: typedSearchState(
        typedLocationList,
        Object.keys(typedChange).length > 0 ? { ...typed, ...typedChange } : undefined,
      ),
    });
  };

  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/locations/new' }) : undefined,
  });

  const columns: DataColumn<Location>[] = [
    {
      id: 'address',
      header: 'Address',
      width: 14,
      sortKey: LocationSort.address,
      isRowHeader: true,
      phone: 'title',
      cell: (l) => (
        <>
          <span className={styles.address}>{streetLine(l) || l.commonPlaceName || `Location ${l.recordNumber}`}</span>
          {isVerified(l) && (
            <>
              {' '}
              <VerifiedMark />
            </>
          )}
        </>
      ),
    },
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 5.5,
      sortKey: LocationSort.recordNumber,
      cell: (l) => <span className={styles.mono}>{l.recordNumber}</span>,
    },
    { id: 'city', header: 'City', width: 7, sortKey: LocationSort.city, cell: (l) => l.city },
    { id: 'zip', header: 'ZIP', width: 4.5, sortKey: LocationSort.zip, cell: (l) => l.zip || '—' },
    {
      id: 'place',
      header: 'Common place',
      width: 12,
      phoneLabel: 'Place',
      sortKey: LocationSort.place,
      cell: (l) => l.commonPlaceName || '—',
    },
    {
      id: 'lock',
      header: 'Lock',
      width: 5.5,
      cell: (l) =>
        l.isLocked ? (
          <LockBadge
            isYou={l.lockedByUserId === user.userId}
            holder={l.lockedByUserId ? holders?.[l.lockedByUserId] : undefined}
          />
        ) : (
          <span className={styles.muted}>Not locked</span>
        ),
    },
  ];

  const filtered = hasFilters(params);

  return (
    <>
      <PageHeader
        eyebrow="Master Location Index"
        title="Locations"
        meta={
          page
            ? `${page.totalCount.toLocaleString()} ${page.totalCount === 1 ? 'location' : 'locations'}${filtered ? (page.totalCount === 1 ? ' matches your filters' : ' match your filters') : ''}`
            : 'Addresses and places'
        }
        actions={
          <>
            <ExportCsvButton
              user={user}
              readPermission={Permissions.locationRead}
              exportList={exportLocationList(params)}
              fallbackName="locations.csv"
            />
            {canCreate && (
              <Link className={styles.primaryLink} to="/locations/new">
                <Plus aria-hidden="true" />
                New location
                {bindings && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
              </Link>
            )}
          </>
        }
      />
      <DeletedMessage />
      {/* Keyed on the URL's filters, so Back and Forward show the filters of the list they restore. */}
      <Filters
        key={JSON.stringify(filterKeys.map((k) => params[k] ?? null))}
        params={params}
        // Another point lists the nearest to it first, whatever the list was sorted by; a header sorts it otherwise.
        onApply={(f) =>
          update({ ...f, page: 1, ...(f.near && f.near !== params.near && { sort: undefined, desc: undefined }) })
        }
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load locations" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Locations"
            columns={columns}
            hidden={hidden}
            rows={page?.items ?? []}
            rowKey={(l) => l.id}
            rowHref={(l) => `/app/locations/${l.id}`}
            // The distance has no column: with it, no header is marked and "Sort by" is left to the user.
            sort={{ key: params.sort, descending: params.desc }}
            onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
            isLoading={isFetching}
            empty={
              filtered ? (
                <>
                  No locations match your filters.{' '}
                  <Link to="/locations" search={{}}>
                    Clear the filters
                  </Link>
                </>
              ) : (
                'No locations recorded yet.'
              )
            }
          />
          {page && (
            <Pager
              label="Location pages"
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

/**
 * "Location #n deleted." after a delete on the record screen, with Undo, which restores it (RestoreLocationCommand,
 * location.delete, the same permission the delete needed) and opens it again.
 */
function DeletedMessage() {
  const [deleted] = useState(takeDeletedNotice);
  const [state, setState] = useState<'shown' | 'restoring' | 'done'>('shown');
  const [error, setError] = useState<unknown>();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  if (!deleted || state === 'done') return null;
  const undo = async () => {
    setState('restoring');
    setError(undefined);
    try {
      const restored = await restoreLocation(deleted.id);
      // Open the record as restore answers it: a read of the record that ended after the delete may have left "not
      // found" in the cache (releasing the lock first re-reads it), and must not be what the record opens with.
      if (isLocation(restored)) queryClient.setQueryData(locationKeys.detail(deleted.id), restored);
      else queryClient.removeQueries({ queryKey: locationKeys.detail(deleted.id) });
      await queryClient.invalidateQueries({ queryKey: locationKeys.all, refetchType: 'none' });
      setState('done');
      await navigate({ to: '/locations/$locationId', params: { locationId: deleted.id } });
    } catch (e) {
      setError(e);
      setState('shown');
    }
  };
  return (
    <>
      <StatusMessage
        kind="success"
        dismissible
        onDismiss={() => setState('done')}
        actions={
          <Button variant="secondary" isDisabled={state === 'restoring'} onPress={() => void undo()}>
            <Undo2 aria-hidden="true" />
            Undo
          </Button>
        }
      >
        Location #{deleted.recordNumber} deleted.
      </StatusMessage>
      {error !== undefined && <ProblemMessage error={error} action="Could not restore the location" />}
    </>
  );
}
