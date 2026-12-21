// Public outputs (roadmap 1.21, D37 to D43; spec "UI (React)", /app/reports/public): the two outputs that leave the agency,
// the media blotter and public statistics. Prepare either; what is prepared waits here for issue, by another person under
// the agency's default separation (D40); what was issued is listed with its output number, the SHA-256 of its stored file
// and a download of that file exactly as it left. An issued output cannot be recalled: a correction is a new issue of the
// same day, or the same table and period, which the list marks "Replaces …". Everything here needs reports.public; the
// server decides who may prepare and who may issue, and says so (mayIssue).
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { FilePlus2, Newspaper, Table2 } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { DataTable, type DataColumn } from '../../../components/DataTable';
import { DownloadPdfButton } from '../../../components/DownloadButtons';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { formatDate } from '../format';
import '../builder/notice';
import {
  issuedFile,
  issuedListQuery,
  mediaBlotter,
  preparedListQuery,
  publicTablesQuery,
  type IssuedSummary,
  type PreparedSummary,
  type PublicTableDefinition,
} from './api';
import { periodLabel } from './periods';
import styles from '../reports.module.css';
import own from './public.module.css';

/** "Media blotter, Dec 7, 2026" or "Victims by sex, 2025": what an output is, from its kind, day or table and period. */
export function outputName(
  o: { kind: string; date?: string | null; table?: string | null; period?: string | null; from?: string | null },
  tables: readonly PublicTableDefinition[] | undefined,
): string {
  if (o.kind === mediaBlotter) return `Media blotter, ${formatDate(o.date)}`;
  const title = tables?.find((t) => t.key === o.table)?.title ?? o.table ?? 'Public statistics';
  return `${title}, ${periodLabel(o.period, o.from)}`;
}

export function PublicOutputsScreen() {
  const navigate = useNavigate();
  const { data: settings } = useAgencySettings();
  const tables = useQuery(publicTablesQuery);
  const prepared = useQuery(preparedListQuery);
  const issued = useQuery(issuedListQuery);
  useEffect(() => {
    document.title = 'Public outputs — Authority Records';
  }, []);
  // An output just issued, said once: the history entry's state is cleared, so Back or a reload does not repeat it.
  const noticeInState = useRouterState({ select: (s) => s.location.state.reportNotice });
  const [notice, setNotice] = useState(noticeInState);
  useEffect(() => {
    if (noticeInState !== undefined) void navigate({ to: '/reports/public', state: {}, replace: true });
  }, [noticeInState, navigate]);

  const at = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  const preparedColumns: DataColumn<PreparedSummary>[] = [
    {
      id: 'output',
      header: 'Output',
      width: 8,
      isRowHeader: true,
      phone: 'title',
      cell: (p) => <span className={styles.recordLink}>{outputName(p, tables.data)}</span>,
    },
    {
      id: 'prepared',
      header: 'Prepared',
      width: 7,
      cell: (p) => `${at(p.preparedAtUtc)} by ${p.preparedByYou ? 'you' : (p.preparedBy ?? 'a former user')}`,
    },
    {
      id: 'entries',
      header: 'Entries',
      width: 6,
      align: 'end',
      cell: (p) =>
        `${p.entries.toLocaleString()} ${p.kind === mediaBlotter ? 'printed' : p.entries === 1 ? 'figure' : 'figures'}`,
    },
    { id: 'issue', header: 'Issue', width: 6, phone: 'badge', cell: (p) => issueState(p) },
  ];

  const byId = new Map((issued.data ?? []).map((i) => [i.id, i]));
  const issuedColumns: DataColumn<IssuedSummary>[] = [
    {
      id: 'number',
      header: 'Output number',
      width: 8,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => <span className={styles.recordLink}>{i.outputNumber}</span>,
    },
    { id: 'output', header: 'Output', width: 8, cell: (i) => outputName(i, tables.data) },
    {
      id: 'issued',
      header: 'Issued',
      width: 7,
      cell: (i) => `${at(i.issuedAtUtc)} by ${i.issuedBy ?? 'a former user'}`,
    },
    { id: 'preparedBy', header: 'Prepared by', width: 8, cell: (i) => i.preparedBy ?? 'A former user' },
    {
      id: 'replaces',
      header: 'Replaces',
      width: 7,
      cell: (i) => {
        if (!i.replacesId) return '—';
        const earlier = byId.get(i.replacesId);
        return earlier
          ? `Replaces the output issued at ${at(earlier.issuedAtUtc)} (${earlier.outputNumber})`
          : 'Replaces an earlier issue';
      },
    },
    {
      id: 'sha',
      header: 'SHA-256',
      width: 7,
      cell: (i) => <code className={own.hash}>{i.sha256}</code>,
    },
    {
      id: 'actions',
      header: 'File and correction',
      width: 11,
      cell: (i) => (
        <div className={own.rowActions}>
          <DownloadPdfButton
            inline
            label="Download"
            busyLabel="Downloading…"
            failure={`Could not download ${i.outputNumber}`}
            send={issuedFile(i.id)}
            fallbackName={`${i.outputNumber}.pdf`}
          />
          {i.kind === mediaBlotter ? (
            <Link to="/reports/public/blotter" search={{ date: i.date ?? undefined }} className={styles.inlineLink}>
              Prepare a correction<span className="sr-only"> of {i.outputNumber}</span>
            </Link>
          ) : (
            <Link
              to="/reports/public/statistics"
              search={{
                table: i.table ?? undefined,
                period: (i.period as 'Month' | 'Quarter' | 'Year' | null) ?? undefined,
                start: i.from ?? undefined,
              }}
              className={styles.inlineLink}
            >
              Prepare a correction<span className="sr-only"> of {i.outputNumber}</span>
            </Link>
          )}
        </div>
      ),
    },
  ];

  return (
    <>
      <PageHeader
        eyebrow="Reports"
        title="Public outputs"
        meta="The media blotter and public statistics: prepared by one person, issued by another"
      />
      <p className={styles.note}>
        What is issued leaves the agency and cannot be recalled. Each output is built from a fixed list of what may
        print; locations are cut to the hundred block (or the area, where the agency chooses) and small numbers are
        withheld. A correction is a new issue that replaces the last one.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      <section aria-labelledby="public-prepare">
        <h2 id="public-prepare" className={styles.sectionTitle}>
          Prepare
        </h2>
        <ul className={styles.catalog}>
          <li className={styles.catalogItem}>
            <Link to="/reports/public/blotter" search={{}} className={styles.catalogLink}>
              <Newspaper aria-hidden="true" />
              Media blotter
            </Link>
            <p className={styles.catalogQuestion}>
              One day&apos;s approved reports and custodial arrests, as the public may see them.
            </p>
          </li>
          <li className={styles.catalogItem}>
            <Link to="/reports/public/statistics" search={{}} className={styles.catalogLink}>
              <Table2 aria-hidden="true" />
              Public statistics
            </Link>
            <p className={styles.catalogQuestion}>
              A table from the fixed catalogue, for a month, quarter or year that has ended.
            </p>
          </li>
        </ul>
      </section>

      <section aria-labelledby="public-prepared" className={styles.dailySection}>
        <h2 id="public-prepared" className={styles.sectionTitle}>
          <FilePlus2 aria-hidden="true" className={own.headingIcon} />
          Waiting for issue{' '}
          {prepared.data && <span className={styles.count}>({prepared.data.length.toLocaleString()})</span>}
        </h2>
        {prepared.error ? (
          <ProblemMessage error={prepared.error} action="Could not load what is waiting for issue" />
        ) : (
          <div className={styles.listCard}>
            <DataTable
              label="Waiting for issue"
              columns={preparedColumns}
              rows={prepared.data ?? []}
              rowKey={(p) => p.id}
              rowHref={(p) => `/app/reports/public/prepared/${p.id}`}
              isLoading={prepared.isPending}
              empty="Nothing is waiting for issue."
            />
          </div>
        )}
      </section>

      <section aria-labelledby="public-issued" className={styles.dailySection}>
        <h2 id="public-issued" className={styles.sectionTitle}>
          Issued {issued.data && <span className={styles.count}>({issued.data.length.toLocaleString()})</span>}
        </h2>
        {issued.error ? (
          <ProblemMessage error={issued.error} action="Could not load the outputs issued" />
        ) : (
          <div className={styles.listCard}>
            <DataTable
              label="Issued"
              columns={issuedColumns}
              rows={issued.data ?? []}
              rowKey={(i) => i.id}
              isLoading={issued.isPending}
              empty="Nothing has been issued yet."
            />
          </div>
        )}
      </section>
    </>
  );
}

/** Whether the reader may issue it, as the server answered (mayIssue), and why not. */
function issueState(p: PreparedSummary): string {
  if (p.mayIssue) return 'You may issue it';
  if (p.held > 0) return `${p.held.toLocaleString()} held ${p.held === 1 ? 'row' : 'rows'} to decide`;
  if (p.preparedByYou) return 'Another person issues it';
  return 'You may not issue it';
}
