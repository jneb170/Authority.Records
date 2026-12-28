// A standard report (roadmap 1.21, D14 to D18; spec "UI (React)"): its filters in the URL, the run's figures as a chart
// and tables, "How this is counted", the as-of time, what the reader's counts leave out, and Print and Export (D32). A
// figure the drill-down can list is a link to the rows it counted (D19). The server decides every figure and refusal;
// the screen shows what it is given, and a part the reader cannot see is named, never shown as zero (D11).
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { RefreshCw } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DownloadPdfButton, ExportCsvButton } from '../../components/DownloadButtons';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { exportReport, reportCatalogQuery, reportRunQuery, type ReportResult, type StandardReport } from './api';
import { BarChart, type BarItem } from './BarChart';
import { drillsDown, formatFigure, formatPeriod, measureKinds } from './format';
import { ReportFilters } from './ReportFilters';
import { ReportNotes } from './ReportNotes';
import { cellLink, defaultComparison, toParameters, type CellTarget, type ReportSearch } from './reportSearch';
import { ReportTables } from './ReportTable';
import styles from './reports.module.css';

/** The agency's units, for the unit filter (config.read; the cases screens read the same route). */
export const unitsQuery = {
  queryKey: ['units', 'active'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) =>
    unwrap(() => api.GET('/api/v1/units', { signal, params: { query: {} } })),
};

export function StandardReportScreen({ reportKey, search }: { reportKey: string; search: ReportSearch }) {
  const navigate = useNavigate({ from: '/reports/standard/$key' });
  const user = useCurrentUser();
  const { data: catalog, error: catalogError } = useQuery(reportCatalogQuery);
  const report = catalog?.standard.find((r) => r.key === reportKey && r.route === 'standard');
  const parameters = toParameters(search, reportKey);
  const run = useQuery({ ...reportRunQuery(reportKey, parameters), enabled: !!report });
  const canReadUnits = hasPermission(user, Permissions.configRead);
  const { data: units } = useQuery({ ...unitsQuery, enabled: canReadUnits });

  useEffect(() => {
    document.title = `${report?.title ?? 'Report'} — Authority Records`;
  }, [report?.title]);

  // The filter form keeps its focus: it remounts only when the URL changes from outside it (Back, Forward, a link),
  // never after its own Run (frontend-conventions, "A filter form keeps its focus"; IncidentListScreen).
  // Compared as the parameters the run sends, so the order of the URL's keys and a default written out (the catalog's
  // link has no period; Run writes the year to date) are the same run.
  const runKey = JSON.stringify(parameters);
  const submitted = useRef<string | null>(null);
  // A counter, not the URL's key: Back to the URL the form started on must remount it too.
  const [formKey, setFormKey] = useState(0);
  const seen = useRef(runKey);
  useEffect(() => {
    if (runKey === seen.current) return;
    seen.current = runKey;
    if (runKey !== submitted.current) setFormKey((k) => k + 1);
    submitted.current = null;
  }, [runKey]);

  if (catalogError) return <ProblemMessage error={catalogError} action="Could not load the reports you may run" />;
  if (!catalog) return <p role="status">Loading the report…</p>;
  if (!report) {
    return (
      <>
        <PageHeader eyebrow="Reports" title="Report not found" meta="There is no report you may run at this address." />
        <Link to="/reports" search={{}}>
          Go to the reports
        </Link>
      </>
    );
  }

  const runWith = (next: ReportSearch) => {
    const nextKey = JSON.stringify(toParameters(next, report.key));
    // Run with the filters unchanged runs the report again; otherwise the new URL is the run.
    if (nextKey === runKey) {
      void run.refetch();
      return;
    }
    submitted.current = nextKey;
    void navigate({ search: next });
  };

  const canPrint = hasPermission(user, Permissions.recordsPrint);
  const slug = report.key;
  return (
    <>
      <PageHeader
        eyebrow="Reports"
        title={report.title}
        meta={report.question}
        actions={
          run.data && (
            <>
              {canPrint && (
                <DownloadPdfButton
                  label="Print"
                  busyLabel="Preparing the PDF…"
                  failure="Could not print the report"
                  send={exportReport(report.key, 'Pdf', parameters)}
                  fallbackName={`${slug}.pdf`}
                />
              )}
              <ExportCsvButton
                user={user}
                readPermission={Permissions.reportsRun}
                exportList={exportReport(report.key, 'Csv', parameters)}
                fallbackName={`${slug}.csv`}
                failure="Could not export the report"
              />
            </>
          )
        }
      />
      <ReportFilters
        key={formKey}
        report={report}
        search={search}
        defaultCompare={defaultComparison(report.key)}
        onRun={runWith}
        canFilterAreas={hasPermission(user, Permissions.locationRead)}
        units={units?.map((u) => ({ id: u.id, label: u.name }))}
      />
      {run.error ? (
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
      ) : !run.data ? (
        <p role="status" className={styles.note}>
          Running the report…
        </p>
      ) : (
        <ReportOutcome
          report={report}
          result={run.data}
          search={search}
          kinds={measureKinds(catalog.measures)}
          measures={catalog.measures}
          isFetching={run.isFetching}
          onRunAgain={() => void run.refetch()}
        />
      )}
    </>
  );
}

function ReportOutcome({
  report,
  result,
  search,
  kinds,
  measures,
  isFetching,
  onRunAgain,
}: {
  measures: readonly { key: string; title: string }[];
  report: StandardReport;
  result: ReportResult;
  search: ReportSearch;
  kinds: ReturnType<typeof measureKinds>;
  isFetching: boolean;
  onRunAgain: () => void;
}) {
  const { data: settings } = useAgencySettings();
  const meta = result.metadata;
  const rows = report.rows.find((r) => r.key === meta.rows);
  const rowsLabel = rows?.label ?? 'Row';
  const columns = report.columns.find((c) => c.key === meta.columns);
  const measure = result.measures?.[0];
  const kind = measure ? kinds.get(measure.key) : undefined;
  const totalColumn = (result.columns ?? []).length > 0 ? 'total' : null;
  const period = formatPeriod(meta.from, meta.to);

  const linkTo = (target: CellTarget, className: string, children: ReactNode) => (
    <Link
      to="/reports/standard/$key/rows"
      params={{ key: report.key }}
      search={cellLink(search, target, meta)}
      className={className}
    >
      {children}
    </Link>
  );

  const byRow: BarItem[] = measure
    ? (result.rows ?? []).map((row) => {
        const cell = row.cells.find((c) => c.measure === measure.key && (c.column ?? null) === totalColumn);
        const value = cell && !cell.suppressed ? (cell.value ?? null) : null;
        const target = { measure: measure.key, row: row.key, column: totalColumn };
        return {
          key: row.key,
          label: row.label,
          value,
          text: cell?.suppressed ? 'Withheld' : formatFigure(value, kind),
          link: drillsDown(kind, value) ? ({ className, children }) => linkTo(target, className, children) : undefined,
        };
      })
    : [];
  // With period columns, the total of every row by period: the trend.
  const byPeriod: BarItem[] =
    measure && meta.columns === 'period' && result.total
      ? (result.columns ?? [])
          .filter((c) => c.key !== 'total')
          .map((c) => {
            const cell = result.total?.cells.find((x) => x.measure === measure.key && x.column === c.key);
            const value = cell && !cell.suppressed ? (cell.value ?? null) : null;
            const target = { measure: measure.key, row: null, column: c.key };
            return {
              key: c.key,
              label: c.label,
              value,
              text: cell?.suppressed ? 'Withheld' : formatFigure(value, kind),
              link: drillsDown(kind, value)
                ? ({ className, children }) => linkTo(target, className, children)
                : undefined,
            };
          })
      : [];

  return (
    <div aria-busy={isFetching || undefined}>
      <section className={styles.runFacts} aria-label="About this run">
        <p className={styles.period}>
          <strong>{period}</strong>
          {columns && meta.columns !== 'none' ? ` · ${rowsLabel} by ${inSentence(columns)}` : ` · ${rowsLabel}`}
        </p>
        <p className={styles.note}>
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
          <p key={c} className={styles.caption}>
            {c}
          </p>
        ))}
      </section>
      {measure && byRow.length > 0 && (
        <BarChart
          title={`${measure.title} by ${rows ? inSentence(rows) : 'row'}`}
          subtitle={
            byRow.length > maxBars
              ? `${period}. The first ${maxBars} of ${byRow.length.toLocaleString()} rows, in the report's order; the table below holds every one.`
              : `${period}. The table below holds every figure.`
          }
          items={byRow.slice(0, maxBars)}
        />
      )}
      {measure && byPeriod.length > 1 && byPeriod.length <= maxBars && (
        <BarChart
          title={`${measure.title}, every row, by period`}
          subtitle={`${period}. The table below holds every figure.`}
          items={byPeriod}
        />
      )}
      <ReportTables
        result={result}
        kinds={kinds}
        title={report.title}
        rowsLabel={rowsLabel}
        cellLink={(target, children) => linkTo(target, styles.cellLink ?? '', children)}
      />
      <ReportNotes notes={meta.howCounted ?? []} measures={measures} />
    </div>
  );
}

/** What the reader should know about the figures before reading them (D2, D3, D11, D34). */
export function ReportStatus({
  refreshing,
  provisional,
  waitingForReview,
  dateEstimated,
  notIncluded,
  notes = [],
}: {
  refreshing: boolean;
  provisional: boolean;
  waitingForReview: number;
  dateEstimated: number;
  notIncluded: { what: string; reason: string }[];
  /** What the figures' kinds and rows mean for reading them (figureNotes). */
  notes?: string[];
}) {
  return (
    <>
      {refreshing && (
        <StatusMessage kind="info" title="The figures are being refreshed">
          Changes made in the last few minutes may not show yet. Run the report again shortly.
        </StatusMessage>
      )}
      {notIncluded.length > 0 && (
        <StatusMessage kind="warning" title="Not included">
          <ul className={styles.plainList}>
            {notIncluded.map((n) => (
              <li key={n.what}>
                {n.what}: {n.reason}
              </li>
            ))}
          </ul>
        </StatusMessage>
      )}
      {(provisional || waitingForReview > 0 || dateEstimated > 0 || notes.length > 0) && (
        <ul className={styles.facts}>
          {provisional && <li>Provisional: recent reports are still being written, reviewed and classified.</li>}
          {waitingForReview > 0 && (
            <li>
              {waitingForReview.toLocaleString()} counted {waitingForReview === 1 ? 'report is' : 'reports are'} waiting
              for review again.
            </li>
          )}
          {dateEstimated > 0 && (
            <li>
              {dateEstimated.toLocaleString()} counted {dateEstimated === 1 ? 'record is' : 'records are'} dated by when
              reported (else entered), since when it occurred is unknown.
            </li>
          )}
          {notes.map((n) => (
            <li key={n}>{n}</li>
          ))}
        </ul>
      )}
    </>
  );
}

/** The most bars a chart draws; a report of more rows (ZIP codes, officers) leaves the rest to its table. */
const maxBars = 30;

/**
 * The notes the printed report carries about reading its figures (ReportOutputLayout.Notes, D4, D6): rows that overlap,
 * how a rate reads, and when a percent change is shown.
 */
export function figureNotes(result: ReportResult, kinds: ReturnType<typeof measureKinds>): string[] {
  const notes: string[] = [];
  if (result.metadata.rowsOverlap)
    notes.push('A record can sit in more than one row, so the rows add up to more than the records counted.');
  if ((result.measures ?? []).some((m) => kinds.get(m.key) === 'Rate'))
    notes.push('A rate is its first count as a share of its second; n/a where nothing was counted below the line.');
  const cells = [...(result.rows ?? []), ...(result.total ? [result.total] : [])].flatMap((r) => r.cells);
  if (cells.some((c) => c.priorPeriod || c.samePeriodLastYear))
    notes.push('A percent change is shown only against an earlier figure of 10 or more.');
  return notes;
}

/** "FBI category" stays as it is, "Most serious charge" reads "most serious charge" inside a sentence; an area layer keeps the name the agency gave it. */
const inSentence = ({ key, label }: { key: string; label: string }) =>
  /^[A-Z][a-z]/.test(label) && !key.startsWith('layer:') ? label.charAt(0).toLowerCase() + label.slice(1) : label;

/** The run's as-of instant in the agency's zone and clock. */
export const formatAsOf = (utc: string, timeZone: string, clock: string) =>
  formatInstant(utcInstant(utc), timeZone, clock);
