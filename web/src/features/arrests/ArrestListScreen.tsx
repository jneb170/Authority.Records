// The arrest list: the status and date filters, sort and page live in the URL (listSearch.ts); the suspect's name lives
// in the history entry's state (components/typedSearch.ts), so a name is never in an address and Back still restores
// it. The server filters, sorts and pages (POST /api/v1/arrests/search, as ArrestList.razor does), and each row opens
// the arrest (Documents/specs/web-arrests.md, "List").
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Plus, Search, Undo2, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { claimFocus } from '../../layout/focusHeading';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { sameBurst, typedSearchState, useTypedSearch } from '../../components/typedSearch';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList, type Everything } from '../../lists/listSettings';
import { StartingFilterNote } from '../../lists/StartingFilterNote';
import {
  ArrestSort,
  arrestListQuery,
  clearArrestDeleted,
  displayNamesQuery,
  exportArrestList,
  type Arrest,
  type ArrestListParams,
} from './api';
import { restoreArrest } from './lifecycle';
import { readArrestTyped, statusOptions, typedArrestList as typedList } from './listSearch';
import { identifierNotSearched, looksLikeIdentifier, safeNameTerm } from './searchTerm';
import { formatWallClock } from './wallClock';
import { useAsksOfStops } from '../field-contacts/StopQuestion';
import styles from './arrests.module.css';
import { answeringOf, describeOfficer, fromRecord } from '../incidents/officers';

/** How long typing pauses before the suspect filter applies, as the classic list's Debouncer.TypingPause (300 ms). */
const typingPauseMs = 300;

export function ArrestListScreen({ params: inUrl }: { params: ArrestListParams }) {
  const navigate = useNavigate({ from: '/arrests' });
  const { hidden, everything } = useRecordList('arrests');
  const typed = readArrestTyped(useTypedSearch(typedList));
  const params: ArrestListParams = { ...inUrl, q: safeNameTerm(typed.q) };
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data, error, isFetching } = useQuery(arrestListQuery(params));
  const canCreate = hasPermission(user, Permissions.arrestWrite);
  const page = data;
  const items = page?.items ?? [];
  const holders = [...new Set(items.map((a) => a.lockedByUserId).filter((x): x is string => Boolean(x)))].sort();
  const { data: names } = useQuery(displayNamesQuery(holders));

  useEffect(() => {
    document.title = 'Arrests — Authority Records';
  }, []);

  /** A change of the list: `q` into the history entry's state (when it is part of the change), the rest into the URL. */
  const update = (change: Partial<ArrestListParams> & Everything, replace = false) => {
    const { q, ...inAddress } = change;
    void navigate({
      search: (prev: Partial<ArrestListParams>) => ({ ...prev, ...inAddress }),
      state: typedSearchState(typedList, 'q' in change ? { q } : undefined),
      replace,
    });
  };

  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/arrests/new', search: {} }) : undefined,
  });

  const clock = settings?.timeDisplayFormat ?? '24h';
  const columns: DataColumn<Arrest>[] = [
    {
      id: 'photo',
      header: 'Photo',
      width: 4.25,
      phone: 'hidden',
      cell: (a) =>
        a.primaryMugshotUrl ? (
          <img
            className={styles.thumb}
            src={a.primaryMugshotUrl}
            alt={`Mugshot of ${a.suspectName ?? `arrest ${a.recordNumber}`}`}
            loading="lazy"
          />
        ) : (
          <span className={styles.muted}>None</span>
        ),
    },
    {
      id: 'suspect',
      header: 'Suspect',
      width: 8,
      sortKey: ArrestSort.suspect,
      isRowHeader: true,
      phone: 'title',
      cell: (a) => a.suspectName || <span className={styles.muted}>No name linked</span>,
    },
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 5.5,
      sortKey: ArrestSort.recordNumber,
      cell: (a) => <span className={styles.mono}>{a.recordNumber}</span>,
    },
    {
      id: 'arrestNum',
      header: 'Arrest #',
      width: 9,
      sortKey: ArrestSort.arrestNum,
      cell: (a) => (a.arrestNum ? <span className={styles.mono}>{a.arrestNum}</span> : '—'),
    },
    {
      id: 'arrestedAt',
      header: 'Arrested at',
      width: 11.5,
      sortKey: ArrestSort.arrestedAt,
      cell: (a) => formatWallClock(a.arrestedAt, a.arrestedAtZone, clock, a.arrestedAtTimeUnknown),
    },
    {
      id: 'status',
      header: 'Status',
      width: 8.5,
      sortKey: ArrestSort.status,
      phone: 'badge',
      // What is missing stands under the status rather than cut off beside it.
      wraps: true,
      cell: (a) => (
        <>
          <StatusBadge status={a.status} />
          {a.isFinalized && <span className={styles.final}> Final</span>}
          {a.stopDataMissing && <span className={styles.tag}>Stop data missing</span>}
          {a.trackingMissing && <span className={styles.tag}>Tracking number missing</span>}
        </>
      ),
    },
    {
      id: 'lock',
      header: 'Lock',
      width: 5.5,
      cell: (a) =>
        a.isLocked ? (
          <LockBadge
            isYou={a.lockedByUserId === user.userId}
            holder={a.lockedByUserId ? names?.[a.lockedByUserId] : undefined}
          />
        ) : (
          <span className={styles.muted}>Not locked</span>
        ),
    },
    {
      // Post-MVP item 1: the officer who answers for the arrest, as the incident list shows the reporting officer.
      id: 'arrestingOfficer',
      header: 'Officer',
      width: 7.75,
      phoneLabel: 'Arresting officer',
      cell: (a) => {
        const arresting = answeringOf(fromRecord(a.officers));
        return arresting ? describeOfficer(arresting) : <span className={styles.muted}>Not named</span>;
      },
    },
  ];

  const total = page?.totalCount;
  return (
    <>
      <PageHeader
        eyebrow="Records"
        title="Arrests"
        meta={total !== undefined ? `${total.toLocaleString()} arrest records` : 'Arrest records'}
        actions={
          <>
            {/* The list as filtered and sorted now; the server withholds juvenile rows and enforces the row cap. */}
            <ExportCsvButton
              user={user}
              readPermission={Permissions.arrestRead}
              exportList={exportArrestList(params)}
              fallbackName="arrests.csv"
            />
            {canCreate && (
              <Link className={styles.primaryLink} to="/arrests/new" search={{}}>
                <Plus aria-hidden="true" />
                New arrest
                {bindings && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
              </Link>
            )}
          </>
        }
      />
      <DeletedNotice />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {/* Keyed on the URL's filters, so Back and Forward show the filters of the list they restore; the suspect text
          follows the history entry inside, so typing is never interrupted. */}
      <Filters
        key={JSON.stringify([
          params.status,
          params.from,
          params.to,
          params.stopDataMissing,
          params.trackingMissing,
          params.magistrateDue,
          params.pastCustodyLimit,
          params.juvenileDue,
        ])}
        params={params}
        onApply={(f, replace) =>
          update({ ...f, everything: everything(hasFilters({ ...params, ...f })), page: 1 }, replace)
        }
      />
      <StartingFilterNote list="arrests" params={params} />
      {error ? (
        <ProblemMessage error={error} action="Could not load arrests" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Arrests"
            columns={columns}
            hidden={hidden}
            rows={items}
            rowKey={(a) => a.id}
            rowHref={(a) => `/app/arrests/${a.id}`}
            sort={{ key: params.sort, descending: params.desc }}
            onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
            isLoading={isFetching}
            empty={
              hasFilters(params)
                ? 'No arrests match your filters. Adjust or clear them to see more.'
                : 'No arrests recorded.'
            }
          />
          {page && (
            <Pager
              label="Arrest pages"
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

function hasFilters(p: ArrestListParams) {
  return Boolean(
    p.q ||
    p.status ||
    p.from ||
    p.to ||
    p.stopDataMissing ||
    p.trackingMissing ||
    p.magistrateDue ||
    p.pastCustodyLimit ||
    p.juvenileDue,
  );
}

type FilterValues = Pick<
  ArrestListParams,
  | 'q'
  | 'status'
  | 'from'
  | 'to'
  | 'stopDataMissing'
  | 'trackingMissing'
  | 'magistrateDue'
  | 'pastCustodyLimit'
  | 'juvenileDue'
>;

/**
 * The suspect filter applies on a typing pause and on Enter; the others on Search (or Enter). A term shaped like an
 * SSN or licence number is never sent or put in the address (searchTerm.ts).
 */
function Filters({
  params,
  onApply,
}: {
  params: ArrestListParams;
  /** `replace`: the history entry is replaced rather than pushed (a later pause in the same burst of typing). */
  onApply: (f: FilterValues, replace: boolean) => void;
}) {
  // Offered only where the agency's state asks for a stop's data.
  const asksOfStops = useAsksOfStops();
  // Offered where the agency says how soon an arrest is reported to the state (none does by default outside Texas).
  const { data: settings } = useAgencySettings();
  const asksForNumber = settings?.arrestNumberAsked ?? false;
  // Offered where the agency holds an arrest to such a limit: its state's law gives one, or its own setting.
  const hasMagistrateLimit = settings?.arrestMagistrateLimitSet ?? false;
  const hasCustodyLimit = settings?.arrestLimitsSet ?? false;
  const [values, setValues] = useState<FilterValues>({
    q: params.q,
    status: params.status,
    from: params.from,
    to: params.to,
    stopDataMissing: params.stopDataMissing,
    trackingMissing: params.trackingMissing,
    magistrateDue: params.magistrateDue,
    pastCustodyLimit: params.pastCustodyLimit,
    juvenileDue: params.juvenileDue,
  });
  // The suspect text this form last asked for, whether that came from a pause in typing, and when: the history entry
  // answers asynchronously, so only a value it did not ask for (Back, Forward) replaces what is in the box.
  const [asked, setAsked] = useState<{ q: string | undefined; byPause: boolean; at: number }>({
    q: params.q,
    byPause: false,
    at: 0,
  });
  const blockedTerm = looksLikeIdentifier(values.q);
  const apply = (v: FilterValues) => {
    const next = { ...v, q: safeNameTerm(v.q) };
    setAsked({ q: next.q, byPause: false, at: 0 });
    onApply(next, false);
  };

  // Adjusting state while rendering, not in an effect: Back and Forward show the entry's suspect text.
  const [seenQ, setSeenQ] = useState(params.q);
  if (params.q !== seenQ) {
    setSeenQ(params.q);
    if (params.q !== asked.q) {
      setAsked({ q: params.q, byPause: false, at: 0 });
      setValues((v) => ({ ...v, q: params.q }));
    }
  }

  // A pause in typing applies the suspect text alone; the other filters wait for Search. The first pause of a burst
  // adds a history entry and the later ones in the same burst replace it, so Back returns to the list before the
  // search, not to each partial name; a pause after the user has read the results starts a new entry (#365).
  useEffect(() => {
    const q = safeNameTerm(values.q);
    if (q === asked.q || blockedTerm) return;
    const timer = window.setTimeout(() => {
      const now = Date.now();
      setAsked({ q, byPause: true, at: now });
      onApply(
        {
          q,
          status: params.status,
          from: params.from,
          to: params.to,
          stopDataMissing: params.stopDataMissing,
          trackingMissing: params.trackingMissing,
          magistrateDue: params.magistrateDue,
          pastCustodyLimit: params.pastCustodyLimit,
          juvenileDue: params.juvenileDue,
        },
        sameBurst(asked, now),
      );
    }, typingPauseMs);
    return () => window.clearTimeout(timer);
    // Only the typed text restarts the pause: onApply is a new function on every render of the list.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [values.q, asked.q, blockedTerm]);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    apply(values);
  };
  const clear = () => {
    const empty = {
      q: undefined,
      status: undefined,
      from: undefined,
      to: undefined,
      stopDataMissing: undefined,
      trackingMissing: undefined,
      magistrateDue: undefined,
      pastCustodyLimit: undefined,
      juvenileDue: undefined,
    };
    setValues(empty);
    setAsked({ q: undefined, byPause: false, at: 0 });
    onApply(empty, false);
  };
  return (
    <form role="search" aria-label="Filter arrests" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Suspect name contains"
        type="search"
        value={values.q ?? ''}
        onChange={(q) => setValues((v) => ({ ...v, q: q || undefined }))}
        maxLength={100}
        autoComplete="off"
        error={blockedTerm ? identifierNotSearched : undefined}
      />
      <TextField
        label="Arrested from"
        type="date"
        value={values.from ?? ''}
        onChange={(from) => setValues((v) => ({ ...v, from: from || undefined }))}
      />
      <TextField
        label="Arrested to"
        type="date"
        value={values.to ?? ''}
        onChange={(to) => setValues((v) => ({ ...v, to: to || undefined }))}
      />
      <SelectField
        label="Status"
        options={statusOptions(values.status)}
        selectedKey={values.status ?? ''}
        onSelectionChange={(status) => setValues((v) => ({ ...v, status: status || undefined }))}
      />
      {asksOfStops && (
        <CheckboxField
          label="Stop data missing"
          isSelected={values.stopDataMissing ?? false}
          onChange={(on) => setValues((v) => ({ ...v, stopDataMissing: on || undefined }))}
        />
      )}
      {asksForNumber && (
        <CheckboxField
          label="Tracking number missing"
          isSelected={values.trackingMissing ?? false}
          onChange={(on) => setValues((v) => ({ ...v, trackingMissing: on || undefined }))}
        />
      )}
      {hasMagistrateLimit && (
        <CheckboxField
          label="Magistrate due"
          help="People held who no magistrate has seen, close to the agency's limit or past it."
          isSelected={values.magistrateDue ?? false}
          onChange={(on) => setValues((v) => ({ ...v, magistrateDue: on || undefined }))}
        />
      )}
      {hasCustodyLimit && (
        <CheckboxField
          label="Held past a limit"
          help="People held past the limit to see a magistrate, or past the limit to be released when no magistrate has found probable cause. Juveniles kept in the processing office past its limit too."
          isSelected={values.pastCustodyLimit ?? false}
          onChange={(on) => setValues((v) => ({ ...v, pastCustodyLimit: on || undefined }))}
        />
      )}
      {/* For every reader: an officer finds the juveniles' arrests they took part in, whatever else they may see. */}
      <CheckboxField
        label="Juvenile needs someone"
        help="Juveniles’ arrests with something close to its limit or past it: out of the processing office, a parent or guardian told, the case referred or handled."
        isSelected={values.juvenileDue ?? false}
        onChange={(on) => setValues((v) => ({ ...v, juvenileDue: on || undefined }))}
      />
      <div className={styles.filterActions}>
        <Button type="submit" variant="secondary">
          <Search aria-hidden="true" />
          Search
        </Button>
        {(hasFilters(params) || hasFilters({ ...params, ...values })) && (
          <Button variant="quiet" onPress={clear}>
            <X aria-hidden="true" />
            Clear
          </Button>
        )}
      </div>
    </form>
  );
}

/**
 * "Arrest #n deleted." with Undo, after the record's Delete (lifecycle.ts: the history entry's state, never the URL).
 * Shown once: the state is copied here and cleared from the history entry at once, so Back, Forward or a reload does
 * not say it again, and the notice takes focus so a screen reader reads it. Undo restores the arrest (arrest.delete,
 * which the delete needed too) and opens it. Until this screen shows the deleted arrests (the API lists them:
 * GET /arrests/deleted, 1.25 PR 8), this is its only way back (spec, "Lifecycle").
 */
function DeletedNotice() {
  const inState = useRouterState({ select: (s) => s.location.state.arrestDeleted });
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [deleted, setDeleted] = useState(inState);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const noticeRef = useRef<HTMLDivElement>(null);
  const problemRef = useRef<HTMLDivElement>(null);
  // The replace that clears the state stays on this path, so the shell leaves focus alone (useFocusOnNavigate.ts);
  // claimFocus also cancels any heading focus the navigation here asked for.
  useEffect(() => {
    if (inState !== undefined)
      void Promise.resolve(navigate({ to: '/arrests', search: true, state: {}, replace: true })).finally(() =>
        claimFocus(noticeRef.current),
      );
  }, [inState, navigate]);
  if (!deleted) return null;
  const undo = async () => {
    setBusy(true);
    setProblem(undefined);
    try {
      await restoreArrest(deleted.id);
      clearArrestDeleted(queryClient, deleted.id);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['arrests'] }),
        queryClient.invalidateQueries({ queryKey: ['incidents'] }),
      ]);
      await navigate({ to: '/arrests/$arrestId', params: { arrestId: deleted.id } });
    } catch (e) {
      setProblem(e);
      // The Undo button is disabled while it runs, so focus goes to what went wrong, never to the page body.
      requestAnimationFrame(() => problemRef.current?.focus());
    } finally {
      setBusy(false);
    }
  };
  return (
    <div ref={noticeRef} tabIndex={-1}>
      <StatusMessage kind="success" dismissible onDismiss={() => setDeleted(undefined)}>
        Arrest #{deleted.recordNumber} deleted.{' '}
        <Button variant="quiet" isDisabled={busy} onPress={() => void undo()}>
          <Undo2 aria-hidden="true" />
          Undo
        </Button>
      </StatusMessage>
      <div ref={problemRef} tabIndex={-1}>
        {problem !== undefined && problem !== null && (
          <ProblemMessage error={problem} action={`Could not restore arrest #${deleted.recordNumber}`} />
        )}
      </div>
    </div>
  );
}
