// Who has tried the public demo (roadmap 0.1), for Super on the demo's own installation: newest first, when, how long, in
// which roles, from which address and roughly where that is. Never what a visitor opened. The project's own automatic checks
// of the site come in by the same button, so they are apart.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { CheckboxField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StandIn } from '../../components/Value';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  demoVisitsQuery,
  placeOf,
  stayed,
  type DemoVisit,
  type DemoVisitsParams,
  type DemoVisitsSearch,
} from './demoVisitsApi';
import styles from './installation.module.css';

// Super works in no agency, so there is no agency's zone to show a time in: this computer's own.
const here = Intl.DateTimeFormat().resolvedOptions().timeZone;

export function DemoVisitsScreen({ params }: { params: DemoVisitsParams }) {
  const navigate = useNavigate({ from: '/demo-visits' });
  const { data, dataUpdatedAt, error } = useQuery(demoVisitsQuery(params));
  useEffect(() => {
    document.title = 'Demo visits — Authority Records';
  }, []);
  const update = (change: DemoVisitsSearch) =>
    void navigate({ search: (prev: DemoVisitsSearch) => ({ ...prev, ...change }) });

  const columns: DataColumn<DemoVisit>[] = [
    {
      id: 'started',
      header: 'Came in',
      isRowHeader: true,
      phone: 'title',
      width: 13,
      cell: (v) => formatInstant(utcInstant(v.startedUtc), here, '24h'),
    },
    { id: 'stayed', header: 'Stayed', width: 8, cell: (v) => stayed(v, dataUpdatedAt) },
    {
      id: 'place',
      header: 'Roughly from',
      width: 14,
      wraps: true,
      cell: (v) => placeOf(v) ?? <StandIn>Unknown</StandIn>,
    },
    {
      id: 'address',
      header: 'IP address',
      width: 11,
      wraps: true,
      cell: (v) => (v.address ? <span className={styles.address}>{v.address}</span> : <StandIn>Unknown</StandIn>),
    },
    { id: 'roles', header: 'Tried it as', width: 10, wraps: true, cell: (v) => v.roles },
  ];

  const lately = data?.visitorsLastSevenDays;
  return (
    <>
      <PageHeader
        eyebrow="System"
        title="Demo visits"
        meta={
          lately !== undefined &&
          (lately === 0
            ? 'Nobody in the last 7 days'
            : `${lately.toLocaleString('en-US')} ${lately === 1 ? 'visit' : 'visits'} in the last 7 days`)
        }
      />
      <p className={styles.note}>
        Each time somebody pressed &ldquo;Explore the live demo&rdquo;, newest first. The place is a guess from the IP
        address, and can be another city for a phone or a VPN. A visit is kept for a year, also when the demo&rsquo;s
        data is reset.
      </p>
      <div className={styles.filter}>
        <CheckboxField
          label={`Show the project’s own automatic checks instead${data ? ` (${data.automaticChecks.toLocaleString('en-US')})` : ''}`}
          isSelected={params.checks}
          onChange={(checks) => update({ checks: checks || undefined, page: undefined })}
        />
      </div>
      {error ? (
        <ProblemMessage error={error} action="Could not load the visits" />
      ) : !data ? (
        <p role="status">Loading the visits…</p>
      ) : (
        <>
          <DataTable
            label={params.checks ? 'Automatic checks of the demo' : 'Visits to the demo'}
            columns={columns}
            rows={data.visits.items}
            rowKey={(v) => v.id}
            empty={params.checks ? 'No automatic check has come in.' : 'Nobody has tried the demo yet.'}
          />
          {data.visits.totalCount > 0 && (
            <Pager
              label="Demo visit pages"
              page={data.visits.pageNumber}
              pageSize={params.size}
              totalCount={data.visits.totalCount}
              onPageChange={(page) => update({ page })}
              onPageSizeChange={(size) => update({ size, page: undefined })}
            />
          )}
        </>
      )}
      {/* The free data's license asks for this link wherever its results are shown (THIRD-PARTY-NOTICES.md). */}
      <p className={styles.credit}>
        <a className="standaloneLink" href="https://db-ip.com">
          IP Geolocation by DB-IP
        </a>
      </p>
    </>
  );
}
