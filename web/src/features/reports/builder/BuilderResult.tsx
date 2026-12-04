// What a custom report's run shows (D24, D19, D11): for a table or chart, the period, as-of time, records counted, what
// the reader's counts leave out, the chart (bars over one dimension, a line over the period), a table for every measure
// and "How this is counted"; every figure the server can list opens the records it counted below it, a page at a time.
// For a list of records, the rows the run found, each naming and linking its record, a page at a time. The server
// decides every figure and refusal; a part the reader cannot see is named, never shown as zero.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Button as AriaButton } from 'react-aria-components';
import { RefreshCw, X } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { claimFocus } from '../../../layout/focusHeading';
import { Button } from '../../../components/Button';
import { DataTable, type DataColumn } from '../../../components/DataTable';
import { Pager } from '../../../components/Pager';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import type {
  ReportCellReference,
  ReportCellRow,
  ReportMeasure,
  ReportParameters,
  ReportResult,
  ReportRow,
} from '../api';
import { BarChart, type BarItem } from '../BarChart';
import { drillsDown, formatDate, formatFigure, formatPeriod, measureKinds } from '../format';
import { recordHref } from '../recordLinks';
import { ReportNotes } from '../ReportNotes';
import type { CellTarget } from '../reportSearch';
import { ReportTables } from '../ReportTable';
import { figureNotes, formatAsOf, ReportStatus } from '../StandardReportScreen';
import {
  builderCellRowsQuery,
  builderRowsQuery,
  builderRunQuery,
  type BuilderReference,
  type ReportRecordRow,
} from './api';
import { LineChart, type LinePoint } from './LineChart';
import styles from './builder.module.css';
import reportStyles from '../reports.module.css';

/** The most bars a chart draws, and the most small line charts a row dimension draws; the tables hold every row. */
const maxBars = 30;
const maxLines = 12;
const defaultSize = 50;

export interface FiguresProps {
  reference: BuilderReference;
  parameters: ReportParameters;
  /** What the rows are ("Status and ZIP code"), the heading of the row column. */
  rowsLabel: string;
  title: string;
  output: 'Table' | 'BarChart' | 'LineChart';
  measures: readonly ReportMeasure[];
  /** Told of a refusal, so the screen can put a 400's messages beside the definition's sections. */
  onRefused?: (error: unknown) => void;
}

/** A table or chart run: POST /reports/run or /reports/saved/{id}/run, once per Run the user presses. */
export function FiguresResult({ reference, parameters, rowsLabel, title, output, measures, onRefused }: FiguresProps) {
  const queryClient = useQueryClient();
  const run = useQuery(builderRunQuery(reference, parameters));
  useEffect(() => {
    if (run.error) onRefused?.(run.error);
  }, [run.error, onRefused]);
  // The figure whose records are listed, of this run: a new run closes the list of a figure of the one before.
  const runKey = JSON.stringify([reference, parameters, run.dataUpdatedAt]);
  const [opened, setCell] = useState<{ run: string; target: CellTarget; from: string; to: string } | null>(null);
  const cell = opened?.run === runKey ? opened : null;

  if (run.error)
    return (
      <ProblemMessage
        error={run.error}
        action="Could not run the report"
        actions={
          <Button onPress={() => void run.refetch()}>
            <RefreshCw aria-hidden="true" />
            Try again
          </Button>
        }
      />
    );
  if (!run.data)
    return (
      <p role="status" className={reportStyles.note}>
        Running the report…
      </p>
    );
  const result = run.data;
  const open = (target: CellTarget) => {
    // A figure's records listed before this run (or before Run again) are not this figure's: they go, so the list is
    // read anew and its total is the figure's.
    queryClient.removeQueries({ queryKey: ['reports', 'builder-cell-rows', reference], type: 'inactive' });
    setCell({ run: runKey, target, from: result.metadata.from, to: result.metadata.to });
  };
  return (
    <>
      <Figures
        result={result}
        rowsLabel={rowsLabel}
        title={title}
        output={output}
        measures={measures}
        isFetching={run.isFetching}
        onRunAgain={() => void run.refetch()}
        onOpen={open}
      />
      {cell && (
        <CellRows
          // Another figure starts at its first page.
          key={JSON.stringify(cell.target)}
          reference={reference}
          // The records of the figure clicked: the dates the run resolved, so a relative period still lists its rows
          // after midnight (D19).
          parameters={{ ...parameters, from: cell.from, to: cell.to, relative: null }}
          target={cell.target}
          measures={measures}
          onClose={() => setCell(null)}
        />
      )}
    </>
  );
}

function Figures({
  result,
  rowsLabel,
  title,
  output,
  measures,
  isFetching,
  onRunAgain,
  onOpen,
}: {
  result: ReportResult;
  rowsLabel: string;
  title: string;
  output: FiguresProps['output'];
  measures: readonly ReportMeasure[];
  isFetching: boolean;
  onRunAgain: () => void;
  onOpen: (target: CellTarget) => void;
}) {
  const { data: settings } = useAgencySettings();
  const kinds = measureKinds(measures);
  const meta = result.metadata;
  const measure = result.measures?.[0];
  const kind = measure ? kinds.get(measure.key) : undefined;
  const columns = result.columns ?? [];
  const totalColumn = columns.length > 0 ? 'total' : null;
  const period = formatPeriod(meta.from, meta.to);

  const control = (target: CellTarget, className: string, children: ReactNode, label?: string) => (
    <AriaButton className={className} aria-label={label} onPress={() => onOpen(target)}>
      {children}
    </AriaButton>
  );
  const figureOf = (cells: ReportRow['cells'] | undefined, column: string | null) => {
    const c = cells?.find((x) => x.measure === measure?.key && (x.column ?? null) === column);
    return { value: c && !c.suppressed ? (c.value ?? null) : null, suppressed: !!c?.suppressed };
  };

  const bars: BarItem[] =
    output === 'BarChart' && measure
      ? (result.rows ?? []).map((row) => {
          const { value, suppressed } = figureOf(row.cells, totalColumn);
          const target = { measure: measure.key, row: row.key, column: totalColumn };
          return {
            key: row.key,
            label: row.label,
            value,
            text: suppressed ? 'Withheld' : formatFigure(value, kind),
            link: drillsDown(kind, value)
              ? ({ className, children }) => control(target, `${className} ${styles.barRowButton}`, children)
              : undefined,
          };
        })
      : [];
  const periodColumns = columns.filter((c) => c.key !== 'total');
  const linePoints = (cells: ReportRow['cells'] | undefined, row: string | null): LinePoint[] =>
    measure
      ? periodColumns.map((c) => {
          const { value, suppressed } = figureOf(cells, c.key);
          const target = { measure: measure.key, row, column: c.key };
          return {
            key: c.key,
            label: c.label,
            value,
            text: suppressed ? 'Withheld' : formatFigure(value, kind),
            link: drillsDown(kind, value)
              ? ({ className, children, label }) => control(target, className, children, label)
              : undefined,
          };
        })
      : [];
  const lineRows = output === 'LineChart' && meta.rows ? (result.rows ?? []) : [];
  // Small multiples compare rows: with one row, its chart would repeat the total's.
  const multiples = lineRows.length >= 2 && lineRows.length <= maxLines;
  const shared = Math.max(0, ...lineRows.flatMap((r) => periodColumns.map((c) => figureOf(r.cells, c.key).value ?? 0)));

  return (
    <div aria-busy={isFetching || undefined}>
      <section className={reportStyles.runFacts} aria-label="About this run">
        <p className={reportStyles.period}>
          <strong>{period}</strong> · {rowsLabel}
        </p>
        <p className={reportStyles.note}>
          As of {settings ? formatAsOf(meta.asOfUtc, settings.timeZoneId, settings.timeDisplayFormat) : '…'}
          {typeof meta.recordsCounted === 'number' && ` · ${meta.recordsCounted.toLocaleString()} records counted`}
        </p>
        <Button variant="quiet" onPress={onRunAgain} isPending={isFetching}>
          <RefreshCw aria-hidden="true" />
          Run again
        </Button>
        <ReportStatus
          refreshing={!!meta.refreshing}
          provisional={!!meta.provisional}
          waitingForReview={meta.waitingForReview ?? 0}
          dateEstimated={meta.dateEstimated ?? 0}
          notIncluded={meta.notIncluded ?? []}
          notes={figureNotes(result, kinds)}
        />
        {(meta.captions ?? []).map((c) => (
          <p key={c} className={reportStyles.caption}>
            {c}
          </p>
        ))}
      </section>
      {measure && bars.length > 0 && (
        <BarChart
          title={`${measure.title} by ${lowerFirst(rowsLabel)}`}
          subtitle={
            bars.length > maxBars
              ? `${period}. The first ${maxBars} of ${bars.length.toLocaleString()} rows, in the report's order; the table below holds every one.`
              : `${period}. The table below holds every figure.`
          }
          items={bars.slice(0, maxBars)}
        />
      )}
      {output === 'LineChart' && measure && periodColumns.length > 0 && (
        <>
          <LineChart
            title={`${measure.title}${lineRows.length > 0 ? ', every row' : ''}, by period`}
            subtitle={`${period}. The table below holds every figure.`}
            formatValue={(v) => formatFigure(v, kind)}
            points={
              lineRows.length > 0 || !result.rows?.[0]
                ? linePoints(result.total?.cells, null)
                : linePoints(result.rows[0].cells, result.rows[0].key)
            }
          />
          {multiples && (
            <div className={styles.multiples}>
              {lineRows.map((row) => (
                <LineChart
                  key={row.key}
                  small
                  title={row.label}
                  points={linePoints(row.cells, row.key)}
                  max={shared}
                  formatValue={(v) => formatFigure(v, kind)}
                />
              ))}
            </div>
          )}
          {lineRows.length > maxLines && (
            <p className={reportStyles.note}>
              One line for each of {lineRows.length.toLocaleString()} rows would be too many to read: the table below
              holds each row by period.
            </p>
          )}
        </>
      )}
      <ReportTables
        result={result}
        kinds={kinds}
        title={title}
        rowsLabel={rowsLabel}
        cellLink={(target, children) => control(target, `${reportStyles.cellLink} ${styles.linkButton}`, children)}
      />
      <ReportNotes notes={meta.howCounted ?? []} measures={measures} />
    </div>
  );
}

/** The records a figure counted, under the report, a page at a time (POST /reports/cell-rows, audited as a List). */
function CellRows({
  reference,
  parameters,
  target,
  measures,
  onClose,
}: {
  reference: BuilderReference;
  parameters: ReportParameters;
  target: CellTarget;
  measures: readonly ReportMeasure[];
  onClose: () => void;
}) {
  const [page, setPage] = useState(1);
  const [size, setSize] = useState(defaultSize);
  const cell: ReportCellReference = {
    measure: target.measure,
    row: target.row,
    column: target.column,
    period: target.period ?? 'Current',
    part: target.part ?? null,
  };
  const rows = useQuery(builderCellRowsQuery(reference, parameters, cell, page, size));
  const data = rows.data;
  const kind = data ? measureKinds(measures).get(data.measure) : undefined;
  const heading = useRef<HTMLHeadingElement>(null);
  // The list takes the focus when it opens, so it is where the user looks next.
  useEffect(() => {
    if (heading.current) claimFocus(heading.current);
  }, []);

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
  const columns: DataColumn<ReportCellRow>[] = [
    {
      id: 'record',
      header: 'Record',
      isRowHeader: true,
      phone: 'title',
      cell: (r) => (
        <span className={reportStyles.recordLink}>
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

  return (
    <section className={styles.cellRows} aria-labelledby="builder-cell-rows">
      <div className={styles.cellRowsHead}>
        <h2 id="builder-cell-rows" ref={heading} tabIndex={-1} className={reportStyles.sectionTitle}>
          {title}
        </h2>
        <Button variant="quiet" onPress={onClose}>
          <X aria-hidden="true" />
          Close the list
        </Button>
      </div>
      <p className={reportStyles.note}>
        {data
          ? `${data.totalCount.toLocaleString()} ${data.totalCount === 1 ? 'row' : 'rows'} · ${formatPeriod(data.from, data.to)}. `
          : ''}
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
        <div className={reportStyles.listCard}>
          <DataTable
            label={title}
            columns={columns}
            rows={data?.items ?? []}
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
              onPageChange={setPage}
              onPageSizeChange={(s) => {
                setSize(s);
                setPage(1);
              }}
            />
          )}
        </div>
      )}
    </section>
  );
}

/** A list of records (row-level output): POST /reports/rows, a page at a time, each page a List naming its records. */
export function RecordsResult({
  reference,
  parameters,
  title,
  onRefused,
}: {
  reference: BuilderReference;
  parameters: ReportParameters;
  title: string;
  onRefused?: (error: unknown) => void;
}) {
  // A new run starts at its first page: the screen keys this list on the run.
  const [page, setPage] = useState(1);
  const [size, setSize] = useState(defaultSize);
  const rows = useQuery(builderRowsQuery(reference, parameters, page, size));
  const data = rows.data;
  useEffect(() => {
    if (rows.error) onRefused?.(rows.error);
  }, [rows.error, onRefused]);

  if (rows.error)
    return (
      <ProblemMessage
        error={rows.error}
        action="Could not list the records"
        actions={
          <Button onPress={() => void rows.refetch()}>
            <RefreshCw aria-hidden="true" />
            Try again
          </Button>
        }
      />
    );
  const columns: DataColumn<ReportRecordRow>[] = [
    {
      id: 'record',
      header: 'Record',
      isRowHeader: true,
      phone: 'title',
      cell: (r) => (
        <span className={reportStyles.recordLink}>
          {r.recordType} {r.number ?? `#${r.recordNumber}`}
        </span>
      ),
    },
    { id: 'date', header: 'Date', cell: (r) => formatDate(r.date) },
    ...(data?.columns ?? []).map((c, i) => ({
      id: `column-${c.key}`,
      header: c.label,
      cell: (r: ReportRecordRow) => r.values[i] || '—',
    })),
  ];
  return (
    <div aria-busy={rows.isFetching || undefined}>
      {data && (
        <section className={reportStyles.runFacts} aria-label="About this run">
          <p className={reportStyles.period}>
            <strong>{formatPeriod(data.from, data.to)}</strong> · {data.totalCount.toLocaleString()}{' '}
            {data.totalCount === 1 ? 'row' : 'rows'}
          </p>
          <Button variant="quiet" onPress={() => void rows.refetch()} isPending={rows.isFetching}>
            <RefreshCw aria-hidden="true" />
            Run again
          </Button>
          <ReportStatus
            refreshing={!!data.refreshing}
            provisional={false}
            waitingForReview={0}
            dateEstimated={0}
            notIncluded={data.notIncluded ?? []}
          />
          {(data.captions ?? []).map((c) => (
            <p key={c} className={reportStyles.caption}>
              {c}
            </p>
          ))}
        </section>
      )}
      <div className={reportStyles.listCard}>
        <DataTable
          label={title}
          columns={columns}
          rows={data?.items ?? []}
          rowKey={(r) => `${(data?.items ?? []).indexOf(r)}:${r.recordType}:${r.recordId}`}
          rowHref={(r) => recordHref(r.recordType, r.recordId) ?? ''}
          isLoading={rows.isFetching}
          empty={data ? 'No records in this period.' : 'Listing the records…'}
        />
        {data && (
          <Pager
            label="List pages"
            page={data.pageNumber}
            pageSize={data.pageSize}
            totalCount={data.totalCount}
            onPageChange={setPage}
            onPageSizeChange={(s) => {
              setSize(s);
              setPage(1);
            }}
          />
        )}
      </div>
    </div>
  );
}

/** "FBI category" stays as it is, "Most serious charge" reads "most serious charge" inside a sentence. */
const lowerFirst = (text: string) => (/^[A-Z][a-z]/.test(text) ? text.charAt(0).toLowerCase() + text.slice(1) : text);
