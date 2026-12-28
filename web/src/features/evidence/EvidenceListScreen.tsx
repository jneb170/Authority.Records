// The evidence list (roadmap 1.11 PRs 9, 10a and 10b; GET /api/v1/evidence): every item the user may see, the items they hold, the
// checkouts past their due date, or the items confirmed missing, as tabs; filtered by status, reason held and storage location (with the locations beneath
// it), or by the report it was taken in from; sorted by intake, tag or due date. The tab, filters, sort and page are in the
// URL (codes and ids only). The server applies evidence.read's scope and the restricted reports' rules. The tab of what may go is a
// list of its own (GET /evidence/eligible): the server works each item's day out, so it is not filtered, sorted or exported.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { ScanLine, Search, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SelectField } from '../../components/fields';
import { Tabs } from '../../components/Tabs';
import { useRecordList } from '../../lists/listSettings';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  EvidenceSort,
  evidenceListQuery,
  exportEvidence,
  locationsQuery,
  type EvidenceListItem,
  type TagOnlyItem,
  type EvidenceListParams,
  type EvidenceTab,
} from './api';
import { todayIn } from './actTime';
import { formatDate, locationLabel, whereText, type PartyLabel } from './display';
import { eligibleQuery, type EligibleItem } from './dispositionApi';
import { DueText, EvidencePrintPointer, ItemBadge, useEvidenceLabels } from './EvidenceParts';
import { hasFilters, noFilters, type EvidenceFilters, type EvidenceListSearch } from './listSearch';
import {
  reasonLabels,
  reasons,
  retentionRuleText,
  statusLabels,
  statuses,
  type CustodyReason,
  type EvidenceStatus,
} from './labels';
import styles from './evidence.module.css';

const tabLabels: Record<EvidenceTab, string> = {
  all: 'All evidence',
  mine: 'Held by me',
  overdue: 'Overdue',
  missing: 'Missing',
  eligible: 'Kept long enough',
};

const tabDescriptions: Record<EvidenceTab, string> = {
  all: 'Every item you may see, newest intake first.',
  mine: 'The items in your hands: checked out to you, sent back to you, or on their way from you to someone else.',
  overdue: 'Checkouts and hand-offs past their due date, the longest overdue first.',
  missing:
    'Items confirmed missing. One reported missing keeps its status until a second person confirms it, and says so under Where.',
  eligible:
    'Items whose time to be kept has run and that nothing holds, the earliest intake first. None of them goes without a request, its sign-offs and an approval.',
};

export function EvidenceListScreen({ params }: { params: EvidenceListParams }) {
  const navigate = useNavigate({ from: '/evidence' });
  const { hidden } = useRecordList('evidence');
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const isEligible = params.tab === 'eligible';
  const list = useQuery({ ...evidenceListQuery(params), enabled: !isEligible });
  const eligible = useQuery({ ...eligibleQuery(params.page, params.size), enabled: isEligible });
  const { error, isFetching } = isEligible ? eligible : list;
  const page = isEligible ? eligible.data : list.data;
  const labels = useEvidenceLabels();
  const canAct = hasPermission(user, Permissions.evidenceCustody) || hasPermission(user, Permissions.evidenceIntake);
  // The counts are for those who run them and those who answer for what they find; the server decides which each may read.
  const readsCounts =
    hasPermission(user, Permissions.evidenceCustody) ||
    hasPermission(user, Permissions.evidenceAudit) ||
    hasPermission(user, Permissions.evidenceApproveDisposition);

  useEffect(() => {
    document.title = 'Evidence — Authority Records';
  }, []);

  // The filter form remounts only when the URL's filters change from outside it (Back, a link), as the property list does.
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

  const update = (change: Partial<EvidenceListSearch>) =>
    void navigate({ search: (prev: EvidenceListSearch) => ({ ...prev, ...change }) });

  const filtered = !isEligible && (hasFilters(params) || Boolean(params.ownerId));
  const zone = settings?.timeZoneId;
  const context: ColumnContext = {
    partyLabel: labels.party,
    categoryLabel: labels.category,
    meId: user.userId,
    when: (utc) => (settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…'),
    today: zone ? todayIn(zone) : '',
  };

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Property and evidence"
        title="Evidence"
        meta={
          page
            ? `${page.totalCount.toLocaleString()} ${page.totalCount === 1 ? 'item' : 'items'}${filtered ? (page.totalCount === 1 ? ' matches your filters' : ' match your filters') : ''}`
            : 'Items in the agency’s custody, and where each one is'
        }
        actions={
          <div className={styles.headerActions}>
            <Link className={styles.secondaryLink} to="/evidence/mine">
              My evidence
            </Link>
            <Link className={styles.secondaryLink} to="/evidence/locations">
              Locations
            </Link>
            {readsCounts && (
              <Link className={styles.secondaryLink} to="/evidence/inventories" search={{}}>
                Inventories and audits
              </Link>
            )}
            <Link className={styles.secondaryLink} to="/evidence/dispositions" search={{}}>
              Disposition requests
            </Link>
            {!isEligible && (
              <ExportCsvButton
                user={user}
                readPermission={Permissions.evidenceRead}
                exportList={exportEvidence(params)}
                fallbackName="evidence.csv"
              />
            )}
            {canAct && (
              <Link className={styles.primaryLink} to="/evidence/scan">
                <ScanLine aria-hidden="true" />
                Scan station
              </Link>
            )}
          </div>
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      <Tabs
        label="Evidence lists"
        tabs={(Object.keys(tabLabels) as EvidenceTab[]).map((key) => ({ key, label: tabLabels[key] }))}
        selectedKey={params.tab}
        onSelect={(key) =>
          update({
            tab: key === 'all' ? undefined : (key as EvidenceTab),
            page: undefined,
            sort: undefined,
            desc: undefined,
            // The Missing tab is a status itself.
            ...(key === 'missing' ? { status: undefined } : {}),
            // What may go takes no filter, so none is left standing unseen for the next tab.
            ...(key === 'eligible'
              ? { status: undefined, reason: undefined, location: undefined, ownerType: undefined, ownerId: undefined }
              : {}),
          })
        }
      >
        <div className={styles.column}>
          <p className={styles.muted}>{tabDescriptions[params.tab]}</p>
          {!isEligible && params.ownerId && (
            <p>
              Items taken in from one report.{' '}
              <Link
                to="/evidence"
                search={(prev: EvidenceListSearch) => ({
                  ...prev,
                  ownerType: undefined,
                  ownerId: undefined,
                  page: undefined,
                })}
              >
                Show every report’s items
              </Link>
            </p>
          )}
          {!isEligible && (
            <Filters
              key={formKey}
              params={params}
              onApply={(f) => {
                applied.current = filterKey(f);
                update({ ...f, page: undefined });
              }}
            />
          )}
          {error ? (
            <ProblemMessage error={error} action="Could not load the evidence" />
          ) : (
            <div className={styles.listCard}>
              {isEligible ? (
                <DataTable
                  label={`Evidence: ${tabLabels.eligible}`}
                  columns={eligibleColumns(context)}
                  hidden={hidden}
                  rows={eligible.data?.items ?? []}
                  rowKey={(e) => e.item.id}
                  rowHref={(e) => `/app/evidence/${e.item.id}`}
                  isLoading={isFetching}
                  empty="Nothing may go yet: each item is held, or its time to be kept has not run."
                />
              ) : (
                <DataTable
                  label={`Evidence: ${tabLabels[params.tab]}`}
                  columns={listColumns(context)}
                  hidden={hidden}
                  rows={list.data?.items ?? []}
                  rowKey={(i) => i.id}
                  rowHref={(i) => `/app/evidence/${i.id}`}
                  sort={{ key: params.sort, descending: params.desc }}
                  onSortChange={(s) => update({ sort: s.key, desc: s.descending, page: undefined })}
                  isLoading={isFetching}
                  empty={
                    filtered ? (
                      <>
                        No items match your filters.{' '}
                        <Link to="/evidence" search={params.tab === 'all' ? {} : { tab: params.tab }}>
                          Clear the filters
                        </Link>
                      </>
                    ) : params.tab === 'mine' ? (
                      'You hold no evidence.'
                    ) : params.tab === 'overdue' ? (
                      'Nothing is overdue.'
                    ) : params.tab === 'missing' ? (
                      'Nothing is missing.'
                    ) : (
                      'No evidence is recorded yet. An item is taken in from a report’s Property section.'
                    )
                  }
                />
              )}
              {page && (
                <Pager
                  label="Evidence pages"
                  page={page.pageNumber}
                  pageSize={page.pageSize}
                  totalCount={page.totalCount}
                  onPageChange={(p) => update({ page: p })}
                  onPageSizeChange={(size) => update({ size, page: undefined })}
                />
              )}
            </div>
          )}
        </div>
      </Tabs>
    </>
  );
}

interface ColumnContext {
  partyLabel: PartyLabel;
  categoryLabel: (code: string) => string;
  meId: string;
  when: (utc: string) => string;
  today: string;
}

/** What a cell says of an item told by its tag alone, where the server left the value out. */
const notTold = <span className={styles.muted}>—</span>;

export function listColumns(ctx: ColumnContext): DataColumn<EvidenceListItem | TagOnlyItem>[] {
  return [
    {
      id: 'tag',
      header: 'Tag',
      width: 9,
      sortKey: EvidenceSort.tag,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => <span className={styles.tag}>{i.tagNumber}</span>,
    },
    { id: 'status', header: 'Status', width: 7.5, phone: 'badge', cell: (i) => <ItemBadge item={i} /> },
    {
      id: 'category',
      header: 'Category',
      width: 8.5,
      cell: (i) =>
        i.tagOnly ? (
          notTold
        ) : (
          <span className={styles.lines}>
            <span>{ctx.categoryLabel(i.categoryCode)}</span>
            <span className={styles.muted}>{reasonLabels[i.custodyReason]}</span>
          </span>
        ),
    },
    { id: 'where', header: 'Where', width: 14, cell: (i) => whereText(i, ctx.partyLabel, ctx.meId) },
    {
      id: 'intake',
      // When the server recorded the intake, which the sort uses; a late entry's own time is in the item's chain.
      header: 'Intake recorded',
      width: 11.5,
      sortKey: EvidenceSort.intake,
      cell: (i) => (i.tagOnly ? notTold : ctx.when(i.submittedAtUtc)),
    },
    {
      id: 'due',
      header: 'Due back',
      width: 6.5,
      sortKey: EvidenceSort.due,
      cell: (i) => (i.tagOnly ? notTold : <DueText dueOn={i.dueOn} status={i.status} today={ctx.today} />),
    },
  ];
}

/** What may go: the item as the list shows it, the day it may go since, and the rules that day comes from. */
function eligibleColumns(ctx: ColumnContext): DataColumn<EligibleItem>[] {
  const of = Object.fromEntries(listColumns(ctx).map((c) => [c.id, c]));
  const same = (id: string): DataColumn<EligibleItem>[] => {
    const column = of[id];
    if (!column) return [];
    // The server gives this list in one order.
    return [{ ...column, sortKey: undefined, cell: (e) => column.cell(e.item) }];
  };
  return [
    ...same('tag'),
    ...same('status'),
    ...same('category'),
    ...same('where'),
    {
      id: 'since',
      header: 'May go since',
      width: 7.5,
      // An item is listed because its day has come, so a day left out is one the reader may not know (D24).
      cell: (e) =>
        e.retention.eligibleOn ? formatDate(e.retention.eligibleOn) : 'Not shown: a related report decides it',
    },
    {
      id: 'rules',
      header: 'Kept for',
      width: 15,
      wraps: true,
      cell: (e) => (
        <span className={styles.lines}>
          {[...e.retention.rules.map(retentionRuleText), ...e.retention.law].map((text) => (
            <span key={text}>{text}</span>
          ))}
        </span>
      ),
    },
  ];
}

function filterKey(p: EvidenceFilters) {
  return JSON.stringify([p.status ?? '', p.reason ?? '', p.location ?? '']);
}

/** Filters apply on Search (or Enter), so a slow connection is not flooded with requests. */
function Filters({ params, onApply }: { params: EvidenceListParams; onApply: (f: EvidenceFilters) => void }) {
  const [values, setValues] = useState<EvidenceFilters>({
    status: params.status,
    reason: params.reason,
    location: params.location,
  });
  const locations = useQuery(locationsQuery);
  const set = (change: Partial<EvidenceFilters>) => setValues((v) => ({ ...v, ...change }));
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onApply(values);
  };
  const clear = () => {
    setValues(noFilters);
    onApply(noFilters);
  };
  const locationOptions = [
    { id: '', label: 'Every location' },
    ...(locations.data ?? []).map((l) => ({ id: l.id, label: locationLabel(l, locations.data ?? []) })),
    // A location in the URL that is no longer listed (retired) still shows as chosen.
    ...(values.location && locations.data && !locations.data.some((l) => l.id === values.location)
      ? [{ id: values.location, label: 'A location no longer in use' }]
      : []),
  ];
  return (
    <form role="search" aria-label="Filter evidence" className={styles.filters} onSubmit={submit}>
      {params.tab !== 'missing' && (
        <SelectField
          label="Status"
          options={[{ id: '', label: 'Every status' }, ...statuses.map((s) => ({ id: s, label: statusLabels[s] }))]}
          selectedKey={values.status ?? ''}
          onSelectionChange={(s) => set({ status: (s || undefined) as EvidenceStatus | undefined })}
        />
      )}
      <SelectField
        label="Held as"
        options={[{ id: '', label: 'Every reason' }, ...reasons.map((r) => ({ id: r, label: reasonLabels[r] }))]}
        selectedKey={values.reason ?? ''}
        onSelectionChange={(r) => set({ reason: (r || undefined) as CustodyReason | undefined })}
      />
      <SelectField
        label="Storage location"
        help="With the locations inside it."
        options={locationOptions}
        selectedKey={values.location ?? ''}
        onSelectionChange={(location) => set({ location: location || undefined })}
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
