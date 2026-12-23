// The calls list (roadmap 1G.0 PR 8; POST /api/v1/calls/search): every call dispatch sent that the user may see, newest
// first, read-only. Codes, days, the sort and the page are in the URL; a call number or an address is kept in the history
// entry's state and sent in the body. Each row opens the call. For holders of call.read; the import is interface.review's.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { FileUp, Search, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { typedSearchState, useTypedSearch } from '../../components/typedSearch';
import { useRecordList, type Everything } from '../../lists/listSettings';
import { StartingFilterNote } from '../../lists/StartingFilterNote';
import { CallSort, callListQuery, type CallListItem, type CallListParams, type ReportNeed } from './api';
import { needLabels, reportState, typeOf, whenOf, whereOf } from './display';
import { readCallTyped, typedCallList, type CallListSearch } from './listSearch';
import styles from './calls.module.css';

export function CallListScreen({ params: inUrl }: { params: CallListParams }) {
  const navigate = useNavigate({ from: '/calls' });
  const { hidden, everything } = useRecordList('calls');
  const user = useCurrentUser();
  const typed = readCallTyped(useTypedSearch(typedCallList));
  const params: CallListParams = { ...inUrl, q: typed.q?.trim() || undefined };
  const { data: page, error, isFetching } = useQuery(callListQuery(params));
  const { data: settings, error: settingsError } = useAgencySettings();
  const when = (utc: string) => (settings ? whenOf(settings)(utc) : '…');

  useEffect(() => {
    document.title = 'Calls — Authority Records';
  }, []);

  // Remounted only when the filters change from outside the form (Back, Forward, a link), as every list's form is.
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

  /** `q` goes into the history entry's state (when it is part of the change), the rest into the URL. */
  const update = (change: Partial<CallListParams> & Everything) => {
    const { q, ...inAddress } = change;
    void navigate({
      search: (prev: CallListSearch) => ({ ...prev, ...inAddress }) as CallListSearch,
      state: typedSearchState(typedCallList, 'q' in change ? { q } : undefined),
    });
  };

  const columns: DataColumn<CallListItem>[] = [
    {
      id: 'number',
      header: 'Call number',
      cell: (c) => <span className={styles.mono}>{c.callNumber}</span>,
      sortKey: CallSort.number,
      isRowHeader: true,
      phone: 'title',
      width: 9,
    },
    {
      id: 'received',
      header: 'Received',
      cell: (c) => when(c.callReceivedUtc),
      sortKey: CallSort.received,
      width: 11.5,
    },
    { id: 'type', header: 'Type', cell: (c) => typeOf(c), width: 10 },
    { id: 'where', header: 'Address', cell: (c) => whereOf(c) ?? <NotSent />, width: 13 },
    { id: 'units', header: 'Units', cell: (c) => c.units || <NotSent />, width: 6 },
    {
      id: 'reports',
      header: 'Report',
      cell: (c) => <span className={wantsReport(c) ? styles.needed : undefined}>{reportState(c)}</span>,
      width: 8,
    },
  ];

  return (
    <>
      <PageHeader
        eyebrow="Dispatch"
        title="Calls"
        meta={page ? `${page.totalCount.toLocaleString('en-US')} calls for service` : 'Calls for service'}
        actions={
          hasPermission(user, Permissions.interfaceReview) && (
            <Link className={styles.secondaryLink} to="/calls/import" search={{}}>
              <FileUp aria-hidden="true" />
              Import a file
            </Link>
          )
        }
      />
      {settingsError && <ProblemMessage error={settingsError} action="Could not load your agency's settings" />}
      <Filters
        key={formKey}
        params={params}
        onApply={(f) => {
          applied.current = filterKey(f);
          update({ ...f, everything: everything(isFiltered(f)), page: 1 });
        }}
      />
      <StartingFilterNote list="calls" params={params} />
      {error ? (
        <ProblemMessage error={error} action="Could not load the calls" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label="Calls"
            columns={columns}
            hidden={hidden}
            rows={page?.items ?? []}
            rowKey={(c) => c.id}
            rowHref={(c) => `/app/calls/${c.id}`}
            sort={{ key: params.sort, descending: params.desc }}
            onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: 1 })}
            isLoading={isFetching}
            empty={
              isFiltered(params)
                ? 'No call matches your filters.'
                : 'No calls yet. They arrive once a connection to dispatch is on.'
            }
          />
          {page && (
            <Pager
              label="Call pages"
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

const NotSent = () => <span className={styles.muted}>Not sent</span>;

const wantsReport = (c: CallListItem) => c.reports === 0 && c.reportNeed === 'Needed';

type FilterValues = Pick<CallListParams, 'q' | 'from' | 'to' | 'mine' | 'need' | 'hasReport'>;

const filterKey = (p: FilterValues) =>
  JSON.stringify([p.q || null, p.from || null, p.to || null, p.mine ?? null, p.need ?? null, p.hasReport ?? null]);

const isFiltered = (p: FilterValues) => filterKey(p) !== filterKey({});

/** The report filter's choices: what dispatch said and what we hold, as one question. */
const reportChoices = [
  { id: '', label: 'All calls' },
  { id: 'waiting', label: 'Needs a report, has none' },
  { id: 'has', label: 'Has a report' },
  { id: 'none', label: 'Has no report' },
  ...(['Needed', 'NotNeeded', 'NotSaid'] satisfies ReportNeed[]).map((id) => ({ id, label: needLabels[id] })),
];

const reportChoiceOf = ({ need, hasReport }: FilterValues): string =>
  need === 'Needed' && hasReport === false
    ? 'waiting'
    : (need ?? (hasReport === undefined ? '' : hasReport ? 'has' : 'none'));

const reportFilterOf = (choice: string): Pick<FilterValues, 'need' | 'hasReport'> => {
  switch (choice) {
    case 'waiting':
      return { need: 'Needed', hasReport: false };
    case 'has':
      return { need: undefined, hasReport: true };
    case 'none':
      return { need: undefined, hasReport: false };
    case '':
      return { need: undefined, hasReport: undefined };
    default:
      return { need: choice as ReportNeed, hasReport: undefined };
  }
};

function Filters({ params, onApply }: { params: CallListParams; onApply: (f: FilterValues) => void }) {
  const [values, setValues] = useState<FilterValues>({
    q: params.q,
    from: params.from,
    to: params.to,
    mine: params.mine,
    need: params.need,
    hasReport: params.hasReport,
  });
  const searchBox = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply({ ...values, q: values.q?.trim() || undefined });
  };
  const clear = () => {
    const none: FilterValues = {
      q: undefined,
      from: undefined,
      to: undefined,
      mine: undefined,
      need: undefined,
      hasReport: undefined,
    };
    setValues(none);
    onApply(none);
    // Clear goes away once nothing is filtered: the focus goes back to the start of the form, not the page.
    searchBox.current?.focus();
  };
  return (
    <form role="search" aria-label="Filter calls" className={styles.filters} onSubmit={submit}>
      <TextField
        label="Call number or address"
        inputRef={searchBox}
        type="search"
        value={values.q ?? ''}
        maxLength={100}
        onChange={(q) => setValues((v) => ({ ...v, q }))}
      />
      <SelectField
        label="Report"
        options={reportChoices}
        selectedKey={reportChoiceOf(values)}
        onSelectionChange={(choice) => setValues((v) => ({ ...v, ...reportFilterOf(choice) }))}
      />
      <TextField
        label="Received from"
        type="date"
        value={values.from ?? ''}
        onChange={(from) => setValues((v) => ({ ...v, from: from || undefined }))}
      />
      <TextField
        label="Received to"
        type="date"
        value={values.to ?? ''}
        onChange={(to) => setValues((v) => ({ ...v, to: to || undefined }))}
      />
      <CheckboxField
        label="My calls only"
        isSelected={values.mine === true}
        onChange={(mine) => setValues((v) => ({ ...v, mine: mine || undefined }))}
      />
      <div className={styles.filterActions}>
        <Button type="submit">
          <Search aria-hidden="true" />
          Search
        </Button>
        {isFiltered(params) && (
          <Button variant="quiet" onPress={clear}>
            <X aria-hidden="true" />
            Clear
          </Button>
        )}
      </div>
    </form>
  );
}
