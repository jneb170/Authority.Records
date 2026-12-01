// A cell's drill-down (D19): the rows its measure counted, one per offense, victim, charge or record, each naming and
// linking its record, a page at a time. Its total is the cell's, by construction on the server (Review "PR 4", item 1).
// The run's parameters and the cell are in the URL, so the list can be shared and restored with Back; each page read is
// audited as a List naming its records (D31).
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { ArrowLeft } from 'lucide-react';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { reportCatalogQuery, reportCellRowsQuery, type ReportCellRow } from './api';
import { formatDate, formatFigure, formatPeriod, measureKinds } from './format';
import { recordHref } from './recordLinks';
import { toCell, toCellParameters, withoutCell, type CellSearch } from './reportSearch';
import styles from './reports.module.css';

const defaultSize = 50;

export function ReportCellRowsScreen({ reportKey, search }: { reportKey: string; search: CellSearch }) {
  const navigate = useNavigate({ from: '/reports/standard/$key/rows' });
  const { data: catalog } = useQuery(reportCatalogQuery);
  const report = catalog?.standard.find((r) => r.key === reportKey);
  const cell = toCell(search);
  const page = search.page ?? 1;
  const size = search.size ?? defaultSize;
  const parameters = toCellParameters(search, reportKey);
  const rows = useQuery({
    ...reportCellRowsQuery(reportKey, parameters, cell ?? { measure: '', row: null, column: null }, page, size),
    enabled: !!cell,
  });
  const data = rows.data;
  const kind = data ? measureKinds(catalog?.measures).get(data.measure) : undefined;

  // Which figure: its row and column, the period it is of, and for a rate which of its counts.
  const where = data
    ? [
        data.rowLabel ?? 'Every row',
        data.columnLabel,
        data.period === 'PriorPeriod' ? 'prior period' : data.period === 'SamePeriodLastYear' ? 'last year' : undefined,
        data.part === 'Numerator'
          ? "the rate's first count"
          : data.part === 'Denominator'
            ? "the rate's second count"
            : undefined,
      ]
        .filter(Boolean)
        .join(', ')
    : undefined;
  const title = data ? `${data.measureTitle}: ${where}` : 'Records counted';
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  const columns: DataColumn<ReportCellRow>[] = [
    {
      id: 'record',
      header: 'Record',
      isRowHeader: true,
      phone: 'title',
      cell: (r) => (
        <span className={styles.recordLink}>
          {r.recordType} {r.number ?? `#${r.recordNumber}`}
        </span>
      ),
    },
    { id: 'date', header: 'Date', cell: (r) => (r.date ? formatDate(r.date) : '—') },
    { id: 'detail', header: 'What was counted', cell: (r) => r.detail ?? '—' },
    ...(data?.items.some((r) => r.value !== null && r.value !== undefined)
      ? [
          {
            id: 'value',
            header: 'Value',
            align: 'end' as const,
            cell: (r: ReportCellRow) => formatFigure(r.value, kind),
          },
        ]
      : []),
    ...(data?.items.some((r) => r.counted > 1)
      ? [{ id: 'counted', header: 'Rows counted', align: 'end' as const, cell: (r: ReportCellRow) => r.counted }]
      : []),
  ];

  const back = (
    <Link
      to="/reports/standard/$key"
      params={{ key: reportKey }}
      search={withoutCell(search)}
      className={styles.backLink}
    >
      <ArrowLeft aria-hidden="true" />
      Back to {report?.title ?? 'the report'}
    </Link>
  );

  if (!cell) {
    return (
      <>
        <PageHeader eyebrow="Reports" title="Records counted" meta="This address names no figure of the report." />
        {back}
      </>
    );
  }
  return (
    <>
      <PageHeader
        eyebrow={report?.title ?? 'Reports'}
        title={title}
        meta={
          data
            ? `${data.totalCount.toLocaleString()} ${data.unit.toLowerCase()} ${data.totalCount === 1 ? 'row' : 'rows'} · ${formatPeriod(data.from, data.to)}`
            : undefined
        }
      />
      {back}
      <p className={styles.note}>
        The rows this figure counted, each naming its record. Only records you may open are counted.
      </p>
      {data?.refreshing && (
        <StatusMessage kind="info" title="The figures are being refreshed">
          Changes made in the last few minutes may not show yet.
        </StatusMessage>
      )}
      {rows.error ? (
        <ProblemMessage error={rows.error} action="Could not list the records counted" />
      ) : (
        <div className={styles.listCard}>
          <DataTable
            label={title}
            columns={columns}
            rows={data?.items ?? []}
            // Two rows can name the same record, detail and date (two victims of one offense in an incident), so the
            // row's place on the page keeps each id unique.
            rowKey={(r) => `${(data?.items ?? []).indexOf(r)}:${r.recordType}:${r.recordId}`}
            rowHref={(r) => recordHref(r.recordType, r.recordId) ?? ''}
            isLoading={rows.isFetching}
            empty={data ? 'No records on this page.' : 'Listing the records counted…'}
          />
          {data && (
            <Pager
              label="Records counted pages"
              page={data.pageNumber}
              pageSize={data.pageSize}
              totalCount={data.totalCount}
              onPageChange={(p) => void navigate({ search: (prev: CellSearch) => ({ ...prev, page: p }) })}
              onPageSizeChange={(s) =>
                void navigate({ search: (prev: CellSearch) => ({ ...prev, size: s, page: undefined }) })
              }
            />
          )}
        </div>
      )}
    </>
  );
}
