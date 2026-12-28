// The analytics page's charts (Documents/specs/1.21-reports.md, "As built: the analytics page's charts"): where the
// period's offenses happened, on a drawing of the agency's beats with the count written in each and as bars beside it;
// then the last twelve months: offenses by month against the year before and which offenses they were (the home page's
// two charts, from the same run), arrests by month and for what, the share of offenses cleared, and the open cases by
// age. Each is a run of a standard report (charts.ts), so a chart follows the reader's permissions exactly as its report
// does: one whose records the reader cannot read is absent and named (D11), and one that counted nothing is left out.
// Nothing here refreshes on its own, since each run is audited: "Refresh" reads again.
import type { ReactNode } from 'react';
import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { RefreshCw } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { areaLayersQuery } from '../../api/areaLayers';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { Button } from '../../components/Button';
import { SelectField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { BoundaryDrawing, DrawingPlace, mostFigures, type AreaFigure } from '../geofile/BoundaryDrawing';
import {
  agencyToday,
  hasEarlier,
  hasWholeEarlier,
  homeNumbersKeys,
  homeOffensesQuery,
  lastTwelveMonths,
  mixOf,
  offensesParameters,
  totalOf,
  trendOf,
} from '../home/numbers';
import { reportKeys, reportRunQuery } from '../reports/api';
import { BarChart } from '../reports/BarChart';
import { LineChart } from '../reports/builder/LineChart';
import type { AnalyticsPeriod } from './api';
import { periodLabels } from './analyticsSearch';
import {
  areaBars,
  areaCountsOf,
  areaParameters,
  areaRowKey,
  barsFor,
  arrestsParameters,
  caseAges,
  casesParameters,
  clearanceBars,
  clearanceParameters,
  firstLayer,
  formatDay,
  hasEarlierAreas,
  reports,
  topRows,
  type ReportParameters,
  type ReportResult,
} from './charts';
import { BarPlace, LinePlace } from './placeholders';
import { figure, reportSearchOf } from './tiles';
import { useAreaShapes } from './useAreaShapes';
import styles from './analytics.module.css';

type Can = (permission: string) => boolean;

/** The server's answer until an agency's report figures are first built (ReportFactsReadiness.BuildingCode). */
const isBuilding = (error: unknown) => error instanceof ApiProblem && error.code === 'report-facts-building';

/** A link to the standard report a chart is a run of, with the run's own parameters. */
function ReportLink({
  report,
  parameters,
  children,
}: {
  report: string;
  parameters: ReportParameters;
  children: ReactNode;
}) {
  return (
    <Link to="/reports/standard/$key" params={{ key: report }} search={reportSearchOf(parameters)}>
      {children}
    </Link>
  );
}

/** What the report says of how it counted, less the line every internal output carries, which the page says once. */
const ownCaptions = (result: ReportResult | undefined) =>
  (result?.metadata.captions ?? []).filter((c) => !c.startsWith('Counts include only'));

/** "As of 1:50 AM": when a run was counted, which nothing here does again by itself. */
const asOfText = (utc: string, settings: AgencySettings | undefined) =>
  settings ? `As of ${formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat)}.` : null;

/**
 * Where the period's offenses happened: the agency's beats (or another of its layers) drawn with the count in each, and
 * the same counts as bars. For a reader of incidents and locations, as the report by area asks. An agency with no
 * boundaries loaded gets nothing here: its reports still count by ZIP code and city.
 */
export function AreaCountsChart({
  period,
  can,
  settings,
  chosenLayer,
  onLayer,
}: {
  period: AnalyticsPeriod;
  can: Can;
  settings: AgencySettings | undefined;
  /** The layer the user counts by, held by the page, so that it stays while the period changes. */
  chosenLayer: string | undefined;
  onLayer: (id: string) => void;
}) {
  const allowed = can(Permissions.incidentRead) && can(Permissions.locationRead);
  const layers = useQuery({ ...areaLayersQuery, enabled: allowed });
  const layer = layers.data?.find((l) => l.id === chosenLayer) ?? firstLayer(layers.data ?? []);
  const parameters = layer ? areaParameters(period, layer.id) : undefined;
  const run = useQuery({
    ...reportRunQuery(reports.offenses, parameters ?? areaParameters(period, '')),
    enabled: allowed && parameters !== undefined,
  });
  const { list, shapes, state } = useAreaShapes(layer, allowed);

  if (allowed && layers.error && !layers.data)
    return <ProblemMessage error={layers.error} action="Could not read the agency's areas" />;
  if (!allowed || (layers.data && !layer)) return null;
  if (run.error)
    return isBuilding(run.error) ? null : (
      <ProblemMessage error={run.error} action="Could not count the offenses by area" />
    );
  if (!layer || !parameters || !run.data)
    return (
      <>
        <p role="status" className="sr-only">
          Counting by area…
        </p>
        <div className={styles.where} aria-hidden="true">
          <div className={styles.sectionHeader}>
            <div>
              <h3 className={styles.chartHeading}>Where it happened</h3>
              <p className={styles.note}>
                Counting by area… <span className={styles.unseen}>{periodLabels[period]}, Jan 00 to Jan 00, 2026.</span>
              </p>
            </div>
            {/* An agency with beats mostly has districts too: the choice between them takes its room until it is known. */}
            {layers.data?.length !== 1 && (
              <div className={styles.unseen}>
                <SelectField label="Areas" options={[]} />
              </div>
            )}
          </div>
          <div className={styles.whereCharts}>
            {shapes ? (
              <div className={styles.whereDrawing}>
                <BoundaryDrawing areas={shapes} chosen={undefined} label="" />
              </div>
            ) : (
              (!layer || state === 'loading') && (
                <div className={styles.whereDrawing}>
                  <DrawingPlace />
                </div>
              )
            )}
            <BarPlace
              title={layer ? `Offenses by area: ${layer.name}` : 'Offenses by area'}
              subtitle="The most first."
              rows={barsFor(list?.length || 4)}
              note="0 last year"
            />
          </div>
          <p className={`${styles.chartNotes} ${styles.unseen}`}>
            <span>As of 00/00/0000, 00:00.</span>
            {/* What a report says of its boundaries, at its usual length. */}
            <span>
              Patrol beats: each record is in the area it happened in by the boundaries of that day, which changed on
              0000-00-00.
            </span>
            <span>
              Patrol beats: 0 of the records counted, the comparison&rsquo;s among them, happened before there were
              boundaries for that day, and are placed by the first there were.
            </span>
            <span className={styles.linkPlace}>See the report by area</span>
          </p>
        </div>
      </>
    );

  const counts = areaCountsOf(run.data, list);
  // The report keys an area by its code in capitals; the drawing asks by the code its boundary carries.
  const byKey = new Map(counts.areas.map((a) => [a.code, a.value]));
  const figures = new Map<string, AreaFigure>(
    (shapes ?? []).flatMap((a) => {
      const value = byKey.get(areaRowKey(a.code));
      return value === undefined
        ? []
        : [[a.code, { text: figure(value), share: counts.most > 0 ? value / counts.most : 0 }] as const];
    }),
  );
  const written =
    figures.size > 0 && figures.size === shapes?.length && figures.size <= mostFigures
      ? 'a drawing with the count written in each area'
      : 'a drawing of the areas';
  const meta = run.data.metadata;
  const title = `Offenses by area: ${layer.name}`;
  const span = `${periodLabels[period]}, ${formatDay(meta.from)} to ${formatDay(meta.to)}`;
  return (
    <section className={styles.where} aria-labelledby="analytics-where" aria-busy={run.isFetching || undefined}>
      <div className={styles.sectionHeader}>
        <div>
          <h3 id="analytics-where" className={styles.chartHeading}>
            Where it happened
          </h3>
          <p className={styles.note}>
            {figure(counts.total)} {counts.total === 1 ? 'offense' : 'offenses'}. {span}.
          </p>
        </div>
        {(layers.data?.length ?? 0) > 1 && (
          <SelectField
            label="Areas"
            options={(layers.data ?? []).map((l) => ({ id: l.id, label: l.name }))}
            selectedKey={layer.id}
            onSelectionChange={(id) => onLayer(String(id))}
          />
        )}
      </div>
      <div className={styles.whereCharts}>
        {state === 'loading' && (
          <div className={styles.whereDrawing}>
            <DrawingPlace />
          </div>
        )}
        {shapes && (
          <div className={styles.whereDrawing}>
            <BoundaryDrawing
              areas={shapes}
              chosen={undefined}
              figures={figures}
              label={`${title}, ${span}: ${written}. The chart beside it lists the same counts.`}
            />
          </div>
        )}
        <BarChart
          title={title}
          subtitle={
            hasEarlierAreas(counts) ? 'The most first, with the same days last year under each.' : 'The most first.'
          }
          items={areaBars(counts)}
        />
      </div>
      <p className={styles.chartNotes}>
        {counts.unplaced && <span>Some offenses are not placed in an area yet, so any area's count may be low.</span>}
        {state === 'failed' && (
          <span>
            The agency&rsquo;s areas could not be read, so there is no drawing and an area with no offenses may be
            missing.
          </span>
        )}
        <span>{asOfText(meta.asOfUtc, settings)}</span>
        {ownCaptions(run.data).map((caption) => (
          <span key={caption}>{caption}</span>
        ))}
        <ReportLink report={reports.offenses} parameters={parameters}>
          See the report by area
        </ReportLink>
      </p>
    </section>
  );
}

/** The last twelve months, for whoever may read each chart's records. */
export function YearCharts({
  can,
  settings,
  settingsFailed,
}: {
  can: Can;
  settings: AgencySettings | undefined;
  /** Without the agency's settings there is no "today", so nothing is coming to hold a place for. */
  settingsFailed: boolean;
}) {
  const client = useQueryClient();
  // The day the page was opened, or last refreshed: each run is audited, so midnight passing asks for nothing.
  const [readAt, setReadAt] = useState(() => new Date());
  const timeZone = settings?.timeZoneId;
  const today = agencyToday(timeZone, readAt);
  const span = today ? lastTwelveMonths(today) : null;
  const from = span?.from ?? '';
  const to = span?.to ?? '';
  const known = span !== null;
  const incidents = known && can(Permissions.incidentRead);
  const readsClearances = can(Permissions.arrestRead) && can(Permissions.citationRead);
  // Cases follow their incidents: the report asks for both reads.
  const readsCases = can(Permissions.incidentRead) && can(Permissions.caseRead);
  const offenses = useQuery({ ...homeOffensesQuery(from, to), enabled: incidents });
  const clearance = useQuery({
    ...reportRunQuery(reports.clearance, clearanceParameters(from, to)),
    // The share cleared is counted through arrests and citations: a reader of not both is given none (D11).
    enabled: incidents && readsClearances,
  });
  const arrests = useQuery({
    ...reportRunQuery(reports.arrests, arrestsParameters(from, to)),
    enabled: known && can(Permissions.arrestRead),
  });
  const cases = useQuery({
    ...reportRunQuery(reports.cases, casesParameters(from, to)),
    enabled: known && readsCases,
  });
  const runs = [offenses, clearance, arrests, cases];
  const asked = incidents || (known && (can(Permissions.arrestRead) || readsCases));
  const failures = [
    { what: 'offenses', error: offenses.error },
    { what: 'offenses cleared', error: clearance.error },
    { what: 'arrests', error: arrests.error },
    { what: 'open cases', error: cases.error },
  ].filter((f) => f.error && !isBuilding(f.error));

  const trend = offenses.data ? trendOf(offenses.data, offenses.data.metadata?.to ?? to) : [];
  const mix = offenses.data ? mixOf(offenses.data) : [];
  const total = offenses.data ? totalOf(offenses.data) : null;
  const compared = hasEarlier(trend);
  const arrestTrend = arrests.data ? trendOf(arrests.data, arrests.data.metadata?.to ?? to) : [];
  const arrestMix = arrests.data ? topRows(arrests.data, 5, 'All other charges') : [];
  const arrestTotal = arrests.data ? totalOf(arrests.data) : null;
  const arrestsCompared = hasEarlier(arrestTrend);
  const cleared = clearance.data ? clearanceBars(clearance.data) : [];
  const ages = cases.data ? caseAges(cases.data) : [];

  // What is still to be answered, which holds its chart's place: before the settings say what day it is, too.
  const awaited = (allowed: boolean, run: { data: unknown; error: unknown }) =>
    allowed && !settingsFailed && !run.data && !run.error;
  const awaitingOffenses = awaited(can(Permissions.incidentRead), offenses);
  const awaitingArrests = awaited(can(Permissions.arrestRead), arrests);
  const awaitingClearance = awaited(can(Permissions.incidentRead) && readsClearances, clearance);
  const awaitingCases = awaited(readsCases, cases);
  const pending = awaitingOffenses || awaitingArrests || awaitingClearance || awaitingCases;
  const building = runs.some((r) => isBuilding(r.error));
  // What the runs say of themselves: the oldest's time, since the offenses may be the home page's, read before the rest.
  const metas = runs.flatMap((r) => (r.data?.metadata ? [r.data.metadata] : []));
  const oldest = metas
    .map((m) => m.asOfUtc)
    .filter(Boolean)
    .sort()[0];
  const drawn = mix.length > 0 || arrestMix.length > 0 || cleared.length > 0 || ages.length > 0;
  const unreadForClearance = [!can(Permissions.arrestRead) && 'arrests', !can(Permissions.citationRead) && 'citations']
    .filter(Boolean)
    .join(' or ');
  // What a role cannot read is named, never drawn as nothing (D11).
  const withheld = [
    !can(Permissions.incidentRead) && 'offenses and clearances (your role cannot read incidents)',
    !can(Permissions.arrestRead) && 'arrests (your role cannot read arrests)',
    can(Permissions.incidentRead) && !readsClearances && `clearances (your role cannot read ${unreadForClearance})`,
    !readsCases &&
      `open cases (your role cannot read ${can(Permissions.caseRead) ? 'the incidents they belong to' : 'cases'})`,
  ].filter((w): w is string => typeof w === 'string');

  const refresh = () => {
    const now = new Date();
    setReadAt(now);
    // On another day the runs are of other dates, and are read for being new.
    if (agencyToday(timeZone, now) !== today) return;
    void client.invalidateQueries({ queryKey: homeNumbersKeys.offenses(from, to) });
    for (const [report, parameters] of [
      [reports.clearance, clearanceParameters(from, to)],
      [reports.arrests, arrestsParameters(from, to)],
      [reports.cases, casesParameters(from, to)],
    ] as const)
      void client.invalidateQueries({ queryKey: reportKeys.run(report, parameters) });
  };

  return (
    <section
      aria-labelledby="analytics-year"
      className={styles.section}
      aria-busy={runs.some((r) => r.isFetching) || undefined}
    >
      <div className={styles.sectionHeader}>
        <div>
          <h2 id="analytics-year" className={styles.sectionTitle}>
            The last 12 months
          </h2>
          {span ? (
            <p className={styles.note}>
              {formatDay(span.from)} to {formatDay(span.to)}
            </p>
          ) : (
            pending && (
              <p className={`${styles.note} ${styles.unseen}`} aria-hidden="true">
                Counting…
              </p>
            )
          )}
        </div>
        <Button
          variant="quiet"
          aria-label="Refresh the last 12 months"
          onPress={refresh}
          isPending={runs.some((r) => r.isFetching)}
        >
          <RefreshCw aria-hidden="true" />
          Refresh
        </Button>
      </div>
      {failures.map((f) => (
        <ProblemMessage key={f.what} error={f.error} action={`Could not count the ${f.what}`} />
      ))}
      {building && (
        <p className={styles.note} role="status">
          The agency&rsquo;s figures are being prepared for the first time. Press Refresh in a few minutes.
        </p>
      )}
      {pending && !drawn && (
        <p className="sr-only" role="status">
          Counting…
        </p>
      )}
      {!pending && !drawn && failures.length === 0 && !building && asked && (
        <p className={styles.note}>Nothing was counted in the last 12 months.</p>
      )}
      {drawn && metas.some((m) => m.refreshing) && (
        <StatusMessage kind="info" title="The figures are being refreshed">
          Changes made in the last few minutes may not show yet.
        </StatusMessage>
      )}
      {awaitingOffenses && (
        <div className={styles.charts}>
          <LinePlace title="Offenses by month" />
          <BarPlace title="Most reported offenses" subtitle="By how many were reported." rows={6} />
        </div>
      )}
      {mix.length > 0 && total && (
        <div className={styles.charts}>
          <LineChart
            title="Offenses by month"
            subtitle={[`${total.figure} in the last 12 months`, hasWholeEarlier(trend) ? total.against?.text : null]
              .filter(Boolean)
              .join('. ')}
            name="Last 12 months"
            points={trend.map((p) => ({ key: p.key, label: p.label, value: p.value, text: p.text }))}
            earlier={compared ? { name: 'The 12 months before', points: trend.map((p) => p.earlier) } : undefined}
          />
          <BarChart title="Most reported offenses" subtitle="By how many were reported." items={mix} />
        </div>
      )}
      {awaitingArrests && (
        <div className={styles.charts}>
          <LinePlace title="Arrests by month" />
          <BarPlace title="What the arrests were for" subtitle="Each arrest by its most serious charge." rows={6} />
        </div>
      )}
      {arrestMix.length > 0 && arrestTotal && (
        <div className={styles.charts}>
          <LineChart
            title="Arrests by month"
            subtitle={[
              `${arrestTotal.figure} in the last 12 months`,
              hasWholeEarlier(arrestTrend) ? arrestTotal.against?.text : null,
            ]
              .filter(Boolean)
              .join('. ')}
            name="Last 12 months"
            points={arrestTrend.map((p) => ({ key: p.key, label: p.label, value: p.value, text: p.text }))}
            earlier={
              arrestsCompared ? { name: 'The 12 months before', points: arrestTrend.map((p) => p.earlier) } : undefined
            }
          />
          <BarChart
            title="What the arrests were for"
            subtitle="Each arrest by its most serious charge."
            items={arrestMix}
          />
        </div>
      )}
      {(cleared.length > 0 || ages.length > 0 || awaitingClearance || awaitingCases) && (
        <div className={`${styles.charts} ${styles.chartsEven}`}>
          {awaitingClearance && (
            <BarPlace
              title="Offenses cleared"
              subtitle="Of the offenses that occurred in the 12 months, the share cleared since, by arrest or exceptionally."
              rows={3}
              note="00 of 00 cleared"
            />
          )}
          {cleared.length > 0 && (
            <BarChart
              title="Offenses cleared"
              subtitle="Of the offenses that occurred in the 12 months, the share cleared since, by arrest or exceptionally."
              items={cleared}
              max={100}
            />
          )}
          {awaitingCases && (
            <BarPlace
              title="Open cases by age"
              subtitle="The cases open now, by how long each has been open."
              rows={5}
            />
          )}
          {ages.length > 0 && (
            <BarChart
              title="Open cases by age"
              subtitle="The cases open now, by how long each has been open."
              items={ages}
            />
          )}
        </div>
      )}
      {/* Held until every run has answered: each adds its own link and words, and the map would move with each. */}
      {pending && (
        <p className={`${styles.chartNotes} ${styles.unseen}`} aria-hidden="true">
          <span>As of 00/00/0000, 00:00.</span>
          <span>Provisional: recent reports are still being written, reviewed and classified.</span>
          <span>No line for the year before yet: the records do not reach back far enough to draw one.</span>
          <span>Suspended cases are not open cases: the summary counts them, and ages them from their suspension.</span>
          <span className={styles.chartLinks}>
            The reports that count these: <span className={styles.linkPlace}>Offenses</span>
            <span className={styles.linkPlace}>Arrests</span>
            <span className={styles.linkPlace}>Clearance</span>
            <span className={styles.linkPlace}>Case workload</span>
          </span>
        </p>
      )}
      {drawn && !pending && (
        <p className={styles.chartNotes}>
          {oldest && <span>{asOfText(oldest, settings)}</span>}
          {metas.some((m) => m.provisional) && (
            <span>Provisional: recent reports are still being written, reviewed and classified.</span>
          )}
          {(mix.length > 0 || arrestMix.length > 0) && !(compared || arrestsCompared) && (
            <span>No line for the year before yet: the records do not reach back far enough to draw one.</span>
          )}
          {ownCaptions(cases.data).map((caption) => (
            <span key={caption}>{caption}</span>
          ))}
          {withheld.length > 0 && <span>Not included: {withheld.join('; ')}.</span>}
          <span className={styles.chartLinks}>
            The reports that count these:
            {mix.length > 0 && (
              <ReportLink report={reports.offenses} parameters={offensesParameters(from, to)}>
                Offenses
              </ReportLink>
            )}
            {arrestMix.length > 0 && (
              <ReportLink report={reports.arrests} parameters={arrestsParameters(from, to)}>
                Arrests
              </ReportLink>
            )}
            {cleared.length > 0 && (
              <ReportLink report={reports.clearance} parameters={clearanceParameters(from, to)}>
                Clearance
              </ReportLink>
            )}
            {ages.length > 0 && (
              <ReportLink report={reports.cases} parameters={casesParameters(from, to)}>
                Case workload
              </ReportLink>
            )}
          </span>
        </p>
      )}
      {!drawn && withheld.length > 0 && <p className={styles.note}>Not included: {withheld.join('; ')}.</p>}
    </section>
  );
}
