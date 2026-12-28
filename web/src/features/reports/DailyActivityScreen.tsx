// The daily activity report (D15; spec "UI (React)", /app/reports/daily-activity): a day's (yesterday by default) or a
// shift's incidents first approved, arrests made, citations issued and cases opened and closed, then the drafts waiting.
// Each section shows only to a reader of its type, and one they cannot read is named, never shown empty (D11). Every
// row links to its record. The date or window is in the URL; Run puts it there, so each audited read (a List naming
// every record shown, D31) is one the user asked for. Print and Export go through 1.7 (D32): the CSV withholds a
// juvenile's rows and the PDF marks them.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Play, RefreshCw } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { DownloadPdfButton, ExportCsvButton } from '../../components/DownloadButtons';
import { DateTimeField } from '../../components/DateTimeField';
import { SelectField, TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { isPartialDateTime } from '../../time/typedTime';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  dailyActivityQuery,
  exportDailyActivity,
  reportCatalogQuery,
  type DailyActivity,
  type DailyWindow,
} from './api';
import type { DailySearch } from './dailySearch';
import { toDailyWindow } from './dailySearch';
import { formatDate } from './format';
import { recordHref } from './recordLinks';
import { ReportNotes } from './ReportNotes';
import { ReportStatus } from './StandardReportScreen';
import styles from './reports.module.css';

type Incident = NonNullable<DailyActivity['incidents']>[number];
type Arrest = NonNullable<DailyActivity['arrests']>[number];
type Citation = NonNullable<DailyActivity['citations']>[number];
type Case = NonNullable<DailyActivity['cases']>[number];

export function DailyActivityScreen({ search }: { search: DailySearch }) {
  const navigate = useNavigate({ from: '/reports/daily-activity' });
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: catalog } = useQuery(reportCatalogQuery);
  const window = toDailyWindow(search);
  const report = useQuery(dailyActivityQuery(window));
  const data = report.data;

  useEffect(() => {
    document.title = 'Daily activity — Authority Records';
  }, []);

  // The filter form keeps its focus: it remounts only when the URL changes from outside it (Back, Forward, a link),
  // never after its own Run (frontend-conventions, "A filter form keeps its focus"; IncidentListScreen).
  // Compared as the window the report reads, whatever the order of the URL's keys.
  const runKey = JSON.stringify(window);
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

  const canPrint = hasPermission(user, Permissions.recordsPrint);
  // A file is of the day on screen: with no date in the URL ("yesterday"), the date the run answered for, so a print
  // after midnight is not of another day.
  const fileWindow: DailyWindow = 'from' in window || window.date || !data?.date ? window : { date: data.date };
  return (
    <>
      <PageHeader
        eyebrow="Reports"
        title="Daily activity"
        meta={data ? windowText(data) : 'What happened yesterday, or on this shift'}
        actions={
          data && (
            <>
              {canPrint && (
                <DownloadPdfButton
                  label="Print"
                  busyLabel="Preparing the PDF…"
                  failure="Could not print the report"
                  send={exportDailyActivity('Pdf', fileWindow)}
                  fallbackName="daily-activity.pdf"
                />
              )}
              <ExportCsvButton
                user={user}
                readPermission={Permissions.reportsRun}
                exportList={exportDailyActivity('Csv', fileWindow)}
                fallbackName="daily-activity.csv"
                failure="Could not export the report"
                // D12: the CSV withholds a juvenile's rows whatever the exporter holds; the screen and the PDF show them.
                note="The file leaves out every row of a juvenile's record."
              />
            </>
          )
        }
      />
      <DailyFilters
        key={formKey}
        search={search}
        timeZone={settings?.timeZoneId}
        onRun={(next) => {
          const nextKey = JSON.stringify(toDailyWindow(next));
          // Run for the same date or shift reads it again; otherwise the new URL is the run.
          if (nextKey === runKey) {
            void report.refetch();
            return;
          }
          submitted.current = nextKey;
          void navigate({ search: next });
        }}
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {report.error ? (
        <ProblemMessage error={report.error} action="Could not run the daily activity report" />
      ) : !data ? (
        <p role="status" className={styles.note}>
          Running the report…
        </p>
      ) : (
        <div aria-busy={report.isFetching || undefined}>
          <section className={styles.runFacts} aria-label="About this run">
            <p className={styles.note}>
              As of{' '}
              {settings
                ? formatInstant(utcInstant(data.asOfUtc), settings.timeZoneId, settings.timeDisplayFormat)
                : '…'}
            </p>
            <Button variant="quiet" onPress={() => void report.refetch()} isPending={report.isFetching}>
              <RefreshCw aria-hidden="true" />
              Run again
            </Button>
            <ReportStatus
              refreshing={data.refreshing}
              provisional={false}
              waitingForReview={0}
              dateEstimated={0}
              notIncluded={data.notIncluded}
            />
            {data.captions.map((c) => (
              <p key={c} className={styles.caption}>
                {c}
              </p>
            ))}
          </section>
          {settings && <DailySections data={data} settings={settings} />}
          {data.drafts && (
            <section aria-labelledby="daily-drafts" className={styles.dailySection}>
              <h2 id="daily-drafts" className={styles.sectionTitle}>
                Waiting now
              </h2>
              <ul className={styles.facts}>
                <li>
                  {data.drafts.notSubmitted.toLocaleString()} draft {plural(data.drafts.notSubmitted, 'report')} not yet
                  submitted
                </li>
                <li>
                  {data.drafts.waitingForFirstReview.toLocaleString()}{' '}
                  {plural(data.drafts.waitingForFirstReview, 'report')} waiting for first review
                </li>
              </ul>
            </section>
          )}
          <ReportNotes notes={data.howCounted} measures={catalog?.measures ?? []} />
        </div>
      )}
    </>
  );
}

const plural = (n: number, word: string) => (n === 1 ? word : `${word}s`);

/** "Nov 30, 2026", or "Nov 30, 2026 22:00 to Dec 1, 2026 06:00" for a shift (agency wall-clock times). */
function windowText(d: DailyActivity): string {
  if (d.from && d.to) return `${wall(d.from)} to ${wall(d.to)}`;
  return d.date ? formatDate(d.date) : '';
}
const wall = (v: string) => `${formatDate(v)} ${v.slice(11, 16)}`;

function DailySections({ data, settings }: { data: DailyActivity; settings: AgencySettings }) {
  const at = (utc: string | null | undefined, date?: string) =>
    utc
      ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat)
      : date
        ? `${formatDate(date)}, time not entered`
        : '—';

  const incidentColumns: DataColumn<Incident>[] = [
    {
      id: 'number',
      header: 'Incident',
      width: 7,
      isRowHeader: true,
      phone: 'title',
      cell: (i) => <span className={styles.recordLink}>{i.number}</span>,
    },
    {
      id: 'offenses',
      header: 'NIBRS offenses',
      width: 7.5,
      cell: (i) => (i.offenses.length ? i.offenses.join('; ') : 'No Group A offense'),
    },
    {
      id: 'occurred',
      header: 'Occurred',
      width: 11.5,
      cell: (i) => `${at(i.occurredAtUtc, i.occurredDate)}${i.occurredEstimated ? ' (date estimated)' : ''}`,
    },
    { id: 'entered', header: 'Entered', width: 11.5, cell: (i) => at(i.enteredAtUtc) },
    { id: 'approved', header: 'First approved', width: 11.5, cell: (i) => at(i.approvedAtUtc) },
    ...(data.incidents?.some((i) => i.address !== null)
      ? [{ id: 'address', header: 'Address', width: 9, cell: (i: Incident) => i.address ?? '—' }]
      : []),
    { id: 'unit', header: 'Owning unit', width: 6.5, cell: (i) => i.owningUnit ?? '—' },
    { id: 'status', header: 'Status', width: 8, phone: 'badge', cell: (i) => `${i.status} · ${i.reviewStatus}` },
  ];
  const arrestColumns: DataColumn<Arrest>[] = [
    {
      id: 'number',
      header: 'Arrest',
      width: 9,
      isRowHeader: true,
      phone: 'title',
      cell: (a) => (
        <>
          <span className={styles.recordLink}>{a.number}</span>
          {a.juvenile && <span className={styles.juvenile}>Juvenile</span>}
        </>
      ),
    },
    { id: 'time', header: 'Made', width: 11.5, cell: (a) => at(a.arrestedAtUtc, a.arrestDate) },
    { id: 'arrestee', header: 'Arrestee', width: 9, cell: (a) => a.arrestee ?? '—' },
    { id: 'charge', header: 'Most serious charge', width: 9, cell: (a) => a.mostSeriousCharge ?? '—' },
    { id: 'status', header: 'Status', width: 8, phone: 'badge', cell: (a) => a.status },
  ];
  const citationColumns: DataColumn<Citation>[] = [
    {
      id: 'number',
      header: 'Citation',
      width: 9,
      isRowHeader: true,
      phone: 'title',
      cell: (c) => <span className={styles.recordLink}>{c.number}</span>,
    },
    { id: 'time', header: 'Issued', width: 11.5, cell: (c) => at(c.issuedAtUtc, c.issueDate) },
    { id: 'description', header: 'Description', width: 16, cell: (c) => c.description },
  ];
  const caseColumns: DataColumn<Case>[] = [
    {
      id: 'incident',
      header: 'Case of incident',
      width: 8,
      isRowHeader: true,
      phone: 'title',
      cell: (c) => c.incidentNumber ?? `#${c.incidentRecordNumber}`,
    },
    { id: 'event', header: 'Event', width: 11, cell: (c) => `${c.event} ${formatDate(c.date)}` },
    { id: 'status', header: 'Status', width: 8, phone: 'badge', cell: (c) => c.status },
    { id: 'disposition', header: 'Disposition', width: 8, cell: (c) => c.disposition ?? '—' },
  ];

  return (
    <>
      {data.incidents && (
        <DailySection
          id="daily-incidents"
          title="Incidents approved"
          rows={data.incidents}
          columns={incidentColumns}
          rowKey={(i) => i.incidentId}
          rowHref={(i) => recordHref('Incident', i.incidentId) ?? ''}
          empty="No incidents were first approved in this window."
        />
      )}
      {data.arrests && (
        <DailySection
          id="daily-arrests"
          title="Arrests made"
          rows={data.arrests}
          columns={arrestColumns}
          rowKey={(a) => a.arrestId}
          rowHref={(a) => recordHref('Arrest', a.arrestId) ?? ''}
          empty="No arrests were made in this window."
        />
      )}
      {data.citations && (
        <DailySection
          id="daily-citations"
          title="Citations issued"
          rows={data.citations}
          columns={citationColumns}
          rowKey={(c) => c.citationId}
          rowHref={(c) => recordHref('Citation', c.citationId) ?? ''}
          empty="No citations were issued in this window."
        />
      )}
      {data.cases && (
        <DailySection
          id="daily-cases"
          title="Cases opened and closed"
          rows={data.cases}
          columns={caseColumns}
          rowKey={(c) => `${c.caseId}:${c.event}`}
          rowHref={(c) => recordHref('Case', c.caseId) ?? ''}
          empty="No cases were opened or closed in this window."
        />
      )}
    </>
  );
}

function DailySection<T>({
  id,
  title,
  rows,
  columns,
  rowKey,
  rowHref,
  empty,
}: {
  id: string;
  title: string;
  rows: T[];
  columns: DataColumn<T>[];
  rowKey: (row: T) => string;
  rowHref: (row: T) => string;
  empty: string;
}) {
  return (
    <section aria-labelledby={id} className={styles.dailySection}>
      <h2 id={id} className={styles.sectionTitle}>
        {title} <span className={styles.count}>({rows.length.toLocaleString()})</span>
      </h2>
      <div className={styles.listCard}>
        <DataTable label={title} columns={columns} rows={rows} rowKey={rowKey} rowHref={rowHref} empty={empty} />
      </div>
    </section>
  );
}

/** A shift's end with both its date and its time. */
const isWhole = (v: string) => v !== '' && !isPartialDateTime(v);

const day = 'day';
const shift = 'shift';

function DailyFilters({
  search,
  onRun,
  timeZone,
}: {
  search: DailySearch;
  onRun: (s: DailySearch) => void;
  timeZone: string | undefined;
}) {
  const [mode, setMode] = useState(search.from && search.to ? shift : day);
  const [date, setDate] = useState(search.date ?? '');
  const [from, setFrom] = useState(search.from ?? '');
  const [to, setTo] = useState(search.to ?? '');
  const [missing, setMissing] = useState(false);
  const run = (e: FormEvent) => {
    e.preventDefault();
    // A shift needs both ends, each whole: with one, the server would answer for yesterday instead.
    if (mode === shift && (!isWhole(from) || !isWhole(to))) {
      setMissing(true);
      return;
    }
    setMissing(false);
    onRun(mode === shift ? { from, to } : { date: date || undefined });
  };
  return (
    <form className={styles.filters} onSubmit={run} aria-label="Report filters">
      <div className={styles.filterGrid}>
        <SelectField
          label="For"
          options={[
            { id: day, label: 'A day' },
            { id: shift, label: 'A shift (up to 24 hours)' },
          ]}
          selectedKey={mode}
          onSelectionChange={setMode}
        />
        {mode === day ? (
          <TextField
            label="Date"
            type="date"
            description="On the agency's calendar. Empty for yesterday."
            value={date}
            onChange={setDate}
          />
        ) : (
          <>
            <DateTimeField
              label="From"
              timeZone={timeZone}
              isRequired
              description="The agency's local time."
              error={missing && !isWhole(from) ? 'Enter when the shift starts.' : undefined}
              value={from}
              onChange={setFrom}
            />
            <DateTimeField
              label="To"
              timeZone={timeZone}
              isRequired
              description="Not included; at most 24 hours after From."
              error={missing && !isWhole(to) ? 'Enter when the shift ends.' : undefined}
              value={to}
              onChange={setTo}
            />
          </>
        )}
      </div>
      <div className={styles.filterActions}>
        <Button type="submit" variant="primary">
          <Play aria-hidden="true" />
          Run report
        </Button>
      </div>
    </form>
  );
}
