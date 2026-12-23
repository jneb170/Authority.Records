// The disposition queue (roadmap 1.11, D14 to D17; PR 10b; GET /api/v1/evidence-dispositions): the requests to end the custody of
// evidence, or to keep it, by where they stand, and those that wait for the user's own sign-off as case officer. Who works on
// evidence asks here (NewDispositionScreen); each request is acted on from its own page. The tab, kind, sort and page are in the URL.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { SelectField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { Tabs } from '../../components/Tabs';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { personText } from './display';
import { dispositionListQuery, type DispositionListItem, type DispositionListParams } from './dispositionApi';
import { DispositionSort, dispositionTabs, mySignOffs, type DispositionListSearch } from './dispositionSearch';
import { EvidencePrintPointer } from './EvidenceParts';
import { dispositionKindLabels, dispositionStatusLabels, type DispositionStatus } from './labels';
import styles from './evidence.module.css';

const statusTone: Record<DispositionStatus, string | undefined> = {
  Requested: styles.badgeWarning,
  Approved: undefined,
  Denied: styles.badgeDanger,
  Cancelled: styles.badgeNeutral,
  Completed: styles.badgeNeutral,
};

export function DispositionStatusBadge({ status }: { status: DispositionStatus }) {
  return (
    <span className={[styles.badge, statusTone[status]].filter(Boolean).join(' ')}>
      {dispositionStatusLabels[status]}
    </span>
  );
}

const every = 'every';

export function DispositionsScreen({ params }: { params: DispositionListParams }) {
  const navigate = useNavigate({ from: '/evidence/dispositions' });
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: page, error, isFetching } = useQuery(dispositionListQuery(params));
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  const tab = params.mySignOff ? mySignOffs : (params.status ?? every);

  useEffect(() => {
    document.title = 'Disposition requests — Authority Records';
  }, []);

  const update = (change: Partial<DispositionListSearch>) =>
    void navigate({ search: (prev: DispositionListSearch) => ({ ...prev, page: undefined, ...change }) });

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title="Disposition requests"
        meta="Returning, destroying or otherwise ending the custody of evidence, and keeping it longer"
        actions={
          <div className={styles.headerActions}>
            <Link className={styles.secondaryLink} to="/evidence" search={{}}>
              All evidence
            </Link>
            {hasPermission(user, Permissions.evidenceCustody) && (
              <Link className={styles.primaryLink} to="/evidence/dispositions/new" search={{}}>
                <Plus aria-hidden="true" />
                New request
              </Link>
            )}
          </div>
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      <Tabs
        label="Disposition requests"
        tabs={[
          { key: every, label: 'All requests' },
          ...Object.entries(dispositionTabs).map(([key, label]) => ({ key, label })),
        ]}
        selectedKey={tab}
        onSelect={(key) => update({ tab: key === every ? undefined : key })}
      >
        <div className={styles.column}>
          {params.mySignOff && (
            <p className={styles.muted}>
              Requests with evidence of a case of yours that cannot go until you say the case no longer needs it.
            </p>
          )}
          {params.item && (
            <p>
              The requests of one item.{' '}
              <Link
                to="/evidence/dispositions"
                search={(prev: DispositionListSearch) => ({ ...prev, item: undefined })}
              >
                Show every request
              </Link>
            </p>
          )}
          <div className={styles.filters}>
            <SelectField
              label="What is asked for"
              options={[
                { id: '', label: 'Anything' },
                ...Object.entries(dispositionKindLabels).map(([id, label]) => ({ id, label })),
              ]}
              selectedKey={params.kind ?? ''}
              onSelectionChange={(key) => update({ kind: key || undefined })}
            />
          </div>
          {error ? (
            <ProblemMessage error={error} action="Could not load the requests" />
          ) : (
            <div className={styles.listCard}>
              <DataTable
                label="Disposition requests"
                columns={columns(when)}
                rows={page?.items ?? []}
                rowKey={(d) => d.id}
                rowHref={(d) => `/app/evidence/dispositions/${d.id}`}
                sort={{ key: params.sort, descending: params.desc }}
                onSortChange={(s) => update({ sort: s.key, desc: s.descending })}
                isLoading={isFetching}
                empty={
                  params.mySignOff
                    ? 'Nothing waits for your sign-off.'
                    : params.kind || params.status || params.item
                      ? 'No requests match.'
                      : 'Nothing has been asked for yet.'
                }
              />
              {page && (
                <Pager
                  label="Request pages"
                  page={page.pageNumber}
                  pageSize={page.pageSize}
                  totalCount={page.totalCount}
                  onPageChange={(p) => update({ page: p })}
                  onPageSizeChange={(size) => update({ size })}
                />
              )}
            </div>
          )}
        </div>
      </Tabs>
    </>
  );
}

const columns = (when: (utc: string) => string): DataColumn<DispositionListItem>[] => [
  {
    id: 'number',
    header: 'Number',
    width: 9,
    sortKey: DispositionSort.number,
    isRowHeader: true,
    phone: 'title',
    cell: (d) => <span className={styles.tag}>Request {d.recordNumber}</span>,
  },
  {
    id: 'status',
    header: 'Status',
    width: 12.5,
    phone: 'badge',
    cell: (d) => <DispositionStatusBadge status={d.status} />,
  },
  { id: 'kind', header: 'What is asked for', width: 11, cell: (d) => dispositionKindLabels[d.kind] },
  { id: 'items', header: 'Items left', width: 6, align: 'end', cell: (d) => d.itemCount.toLocaleString() },
  {
    id: 'requested',
    header: 'Asked',
    width: 11.5,
    sortKey: DispositionSort.requested,
    cell: (d) => when(d.requestedAtUtc),
  },
  { id: 'by', header: 'Asked by', width: 9.5, cell: (d) => personText(d.requestedByName) },
];
