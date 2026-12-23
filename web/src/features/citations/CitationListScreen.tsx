// The citation list: the date and Issued filters, sort and page live in the URL (listSearch.ts); the description
// search lives in the history entry's state, so typed text is never in an address and Back still restores it. The
// server filters, sorts and pages (GET /api/v1/citations, or POST /citations/search with a description), as
// CitationList.razor does, and each row opens the citation (Documents/specs/web-citations.md, "List").
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Search, Undo2, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { claimFocus } from '../../layout/focusHeading';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList, type Everything } from '../../lists/listSettings';
import { StartingFilterNote } from '../../lists/StartingFilterNote';
import { formatWallClock } from '../../time/wallClock';
import {
  CitationSort,
  citationListQuery,
  clearCitationDeleted,
  restoreCitation,
  displayNamesQuery,
  exportCitationList,
  snapshotName,
  type Citation,
  type CitationListParams,
  type IssuedFilter,
} from './api';
import { descriptionMaxLength, issuedOptions } from './listSearch';
import { useAsksOfStops } from '../field-contacts/StopQuestion';
import styles from './citations.module.css';

/** How long typing pauses before the description search applies, as the classic list's Debouncer.TypingPause. */
const typingPauseMs = 300;

/**
 * Pauses this close together are one burst of typing, whose search replaces the history entry the burst's first
 * pause added; a longer gap (the user read the results) starts a new burst with its own entry, so Back returns to it.
 */
const burstGapMs = 2_000;

/** The description as searched: trimmed, as the server trims it, and none when blank. */
const searchText = (text: string) => text.trim() || undefined;

export function CitationListScreen({ params }: { params: CitationListParams }) {
  const navigate = useNavigate({ from: '/citations' });
  const { hidden, everything } = useRecordList('citations');
  const user = useCurrentUser();
  const description = useRouterState({ select: (s) => s.location.state.citationDescription });
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: page, error, isFetching } = useQuery(citationListQuery(params, description));
  const canCreate = hasPermission(user, Permissions.citationWrite);
  // The defendant column is the snapshot, the person as cited, and needs name.read (spec, "Permissions").
  const canReadNames = hasPermission(user, Permissions.nameRead);
  const items = page?.items ?? [];
  const holders = items.map((c) => c.lockedByUserId);
  const { data: names } = useQuery({
    ...displayNamesQuery(holders),
    enabled: hasPermission(user, Permissions.recordsRead) && holders.some(Boolean),
  });

  useEffect(() => {
    document.title = 'Citations — Authority Records';
  }, []);

  /**
   * A change of the URL's filters, sort or page, with the description the new entry's state holds. No default for
   * `desc`: an explicit undefined (Clear) must remove the description, and a default parameter would put it back.
   */
  const update = (change: Partial<CitationListParams> & Everything, desc: string | undefined, replace = false) =>
    void navigate({
      search: (prev: Partial<CitationListParams>) => ({ ...prev, ...change }),
      state: (prev) => ({ ...prev, citationDescription: desc }),
      replace,
    });

  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/citations/new', search: {} }) : undefined,
  });

  const clock = settings?.timeDisplayFormat ?? '24h';
  const columns: DataColumn<Citation>[] = [
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 6.5,
      sortKey: CitationSort.recordNumber,
      isRowHeader: true,
      phone: 'title',
      cell: (c) => <span className={styles.mono}>{c.recordNumber}</span>,
    },
    {
      id: 'citationNum',
      header: 'Citation #',
      width: 9,
      sortKey: CitationSort.citationNum,
      cell: (c) => (c.citationNum ? <span className={styles.mono}>{c.citationNum}</span> : '—'),
    },
    ...(canReadNames
      ? [
          {
            id: 'defendant',
            header: 'Defendant',
            width: 10,
            cell: (c: Citation) => snapshotName(c.atTimeOfName) ?? <span className={styles.muted}>Not recorded</span>,
          },
        ]
      : []),
    {
      id: 'description',
      header: 'Description',
      width: 11.5,
      sortKey: CitationSort.description,
      cell: (c) =>
        c.description ? (
          <span className={styles.truncate} title={c.description}>
            {c.description}
          </span>
        ) : (
          '—'
        ),
    },
    {
      id: 'issueDate',
      header: 'Issue date',
      width: 11.5,
      sortKey: CitationSort.issueDate,
      cell: (c) => formatWallClock(c.issueDate, c.issuedAtZone, clock, c.issuedAtTimeUnknown),
    },
    {
      id: 'issued',
      header: 'Issued',
      width: 6,
      sortKey: CitationSort.issued,
      phone: 'badge',
      cell: (c) => (
        <>
          <StatusBadge status={c.isIssued ? 'Issued' : 'Pending'} />
          {/* An issued citation that lacks something a citation must carry (#382), on every row, not only filtered. */}
          {c.needsCorrection && <span className={styles.flag}>Needs correction</span>}
          {c.stopDataMissing && <span className={styles.flag}>Stop data missing</span>}
        </>
      ),
    },
    {
      id: 'lock',
      header: 'Lock',
      width: 5.5,
      cell: (c) =>
        c.isLocked ? (
          <LockBadge
            isYou={c.lockedByUserId === user.userId}
            holder={c.lockedByUserId ? names?.[c.lockedByUserId] : undefined}
          />
        ) : (
          <span className={styles.muted}>Not locked</span>
        ),
    },
  ];

  const total = page?.totalCount;
  return (
    <>
      <PageHeader
        eyebrow="Records"
        title="Citations"
        meta={total !== undefined ? `${total.toLocaleString()} citation records` : 'Citation records'}
        actions={
          <>
            {/* The list as filtered and sorted now, the description search included. */}
            <ExportCsvButton
              user={user}
              readPermission={Permissions.citationRead}
              exportList={exportCitationList(params, description)}
              fallbackName="citations.csv"
            />
            {canCreate && (
              <Link className={styles.primaryLink} to="/citations/new" search={{}}>
                New citation
                {bindings && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
              </Link>
            )}
          </>
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      <DeletedNotice />
      {/* Keyed on the URL's filters, so Back and Forward show the filters of the list they restore; the description
          follows the history entry inside, so typing is never interrupted. */}
      <Filters
        key={JSON.stringify([params.issued, params.from, params.to, params.stopDataMissing])}
        params={params}
        description={description}
        onApply={(f, desc, replace) =>
          update({ ...f, everything: everything(hasFilters(f, desc)), page: 1 }, desc, replace)
        }
      />
      <StartingFilterNote list="citations" params={params} />
      {error ? (
        <ProblemMessage error={error} action="Could not load citations" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Citations"
            columns={columns}
            hidden={hidden}
            rows={items}
            rowKey={(c) => c.id}
            rowHref={(c) => `/app/citations/${c.id}`}
            sort={{ key: params.sort, descending: params.desc }}
            onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 }, description)}
            isLoading={isFetching}
            empty={hasFilters(params, description) ? 'No citations match your filters.' : 'No citations recorded.'}
          />
          {page && (
            <Pager
              label="Citation pages"
              page={page.pageNumber}
              pageSize={page.pageSize}
              totalCount={page.totalCount}
              onPageChange={(p) => update({ page: p }, description)}
              onPageSizeChange={(size) => update({ size, page: 1 }, description)}
            />
          )}
        </div>
      )}
    </>
  );
}

function filterCount(
  p: Pick<CitationListParams, 'issued' | 'from' | 'to' | 'stopDataMissing'>,
  description: string | undefined,
) {
  return [description, p.issued, p.from, p.to, p.stopDataMissing].filter(Boolean).length;
}

function hasFilters(
  p: Pick<CitationListParams, 'issued' | 'from' | 'to' | 'stopDataMissing'>,
  description: string | undefined,
) {
  return filterCount(p, description) > 0;
}

type FilterValues = Pick<CitationListParams, 'issued' | 'from' | 'to' | 'stopDataMissing'>;

const filtersOf = ({ issued, from, to, stopDataMissing }: CitationListParams): FilterValues => ({
  issued,
  from,
  to,
  stopDataMissing,
});

/**
 * The description applies on a typing pause and on Enter; the dates and Issued on Search (or Enter). The description is
 * sent in a POST body and kept in the history entry's state, never in the address.
 */
function Filters({
  params,
  description,
  onApply,
}: {
  params: CitationListParams;
  description: string | undefined;
  /** `replace`: the history entry is replaced rather than pushed (a later pause in the same burst of typing). */
  onApply: (f: FilterValues, description: string | undefined, replace: boolean) => void;
}) {
  // Offered only where the agency's state asks for a stop's data.
  const asksOfStops = useAsksOfStops();
  const [values, setValues] = useState<FilterValues>(filtersOf(params));
  const [text, setText] = useState(description ?? '');
  // The description this form last asked for, and whether that came from a pause in typing: the history entry answers
  // asynchronously, so only a value it did not ask for (Back, Forward) replaces what is in the box.
  const [asked, setAsked] = useState<{ d: string | undefined; byPause: boolean; at: number }>({
    d: description,
    byPause: false,
    at: 0,
  });

  // Adjusting state while rendering, not in an effect: Back and Forward show the entry's description.
  const [seen, setSeen] = useState(description);
  if (description !== seen) {
    setSeen(description);
    if (description !== asked.d) {
      setAsked({ d: description, byPause: false, at: 0 });
      setText(description ?? '');
    }
  }

  // A pause in typing applies the description alone; the other filters wait for Search. The first pause of a burst
  // adds a history entry and the later ones replace it, so Back returns to the list before the search.
  useEffect(() => {
    const d = searchText(text);
    if (d === asked.d) return;
    const timer = window.setTimeout(() => {
      const now = Date.now();
      setAsked({ d, byPause: true, at: now });
      onApply(filtersOf(params), d, asked.byPause && now - asked.at < burstGapMs);
    }, typingPauseMs);
    return () => window.clearTimeout(timer);
    // Only the typed text restarts the pause: onApply is a new function on every render of the list.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text, asked.d]);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const d = searchText(text);
    setAsked({ d, byPause: false, at: 0 });
    onApply(values, d, false);
  };
  const applied = filterCount(params, description);
  const clear = () => {
    const empty = { issued: undefined, from: undefined, to: undefined, stopDataMissing: undefined };
    setValues(empty);
    setText('');
    setAsked({ d: undefined, byPause: false, at: 0 });
    onApply(empty, undefined, false);
  };
  return (
    <form role="search" aria-label="Filter citations" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Description contains"
        type="search"
        value={text}
        onChange={setText}
        maxLength={descriptionMaxLength}
        autoComplete="off"
      />
      <TextField
        label="Issued from"
        type="date"
        value={values.from ?? ''}
        onChange={(from) => setValues((v) => ({ ...v, from: from || undefined }))}
      />
      <TextField
        label="Issued to"
        type="date"
        value={values.to ?? ''}
        onChange={(to) => setValues((v) => ({ ...v, to: to || undefined }))}
      />
      <SelectField
        label="Issued"
        options={[...issuedOptions]}
        selectedKey={values.issued ?? ''}
        onSelectionChange={(issued) => setValues((v) => ({ ...v, issued: (issued || undefined) as IssuedFilter }))}
        description={
          values.issued === 'correction' ? 'Issued citations that lack something a citation must carry.' : undefined
        }
      />
      {asksOfStops && (
        <CheckboxField
          label="Stop data missing"
          isSelected={values.stopDataMissing ?? false}
          onChange={(on) => setValues((v) => ({ ...v, stopDataMissing: on || undefined }))}
        />
      )}
      <div className={styles.filterActions}>
        <Button type="submit" variant="secondary">
          <Search aria-hidden="true" />
          Search
        </Button>
        {(hasFilters(params, description) || hasFilters(values, searchText(text))) && (
          <Button variant="quiet" onPress={clear}>
            <X aria-hidden="true" />
            Clear
          </Button>
        )}
        {applied > 0 && (
          <span className={styles.muted}>{applied === 1 ? '1 filter applied' : `${applied} filters applied`}</span>
        )}
      </div>
    </form>
  );
}

/**
 * "Citation #n deleted." with Undo, after the record's Delete (CitationActions: the history entry's state, never the
 * URL). Shown once: the state is copied here and cleared from the history entry at once, so Back, Forward or a reload
 * does not say it again, and the notice takes focus so a screen reader reads it. Undo restores the citation
 * (citation.delete, which the delete needed too) and opens it. With no list of deleted citations yet (API gaps, 7), this
 * is the only way back.
 */
function DeletedNotice() {
  const inState = useRouterState({ select: (s) => s.location.state.citationDeleted });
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
      void Promise.resolve(navigate({ to: '/citations', search: true, state: {}, replace: true })).finally(() =>
        claimFocus(noticeRef.current),
      );
  }, [inState, navigate]);
  if (!deleted) return null;
  const undo = async () => {
    setBusy(true);
    setProblem(undefined);
    try {
      await restoreCitation(deleted.id);
      clearCitationDeleted(queryClient, deleted.id);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['citations'] }),
        queryClient.invalidateQueries({ queryKey: ['incidents'] }),
      ]);
      await navigate({ to: '/citations/$citationId', params: { citationId: deleted.id } });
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
        Citation #{deleted.recordNumber} deleted.{' '}
        <Button variant="quiet" isDisabled={busy} onPress={() => void undo()}>
          <Undo2 aria-hidden="true" />
          Undo
        </Button>
      </StatusMessage>
      <div ref={problemRef} tabIndex={-1}>
        {problem !== undefined && problem !== null && (
          <ProblemMessage error={problem} action={`Could not restore citation #${deleted.recordNumber}`} />
        )}
      </div>
    </div>
  );
}
