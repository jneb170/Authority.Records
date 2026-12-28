// The analytics page (roadmap 1.21, D20 and D21; spec "UI (React)", /app/analytics): the agency-wide counts as defined
// measures, for 7 days (the default), 28 days, the month or the year to date, each with the prior period and the same
// period last year, its unit, period, as-of time and "How this is counted", and a link to the standard report that
// counts it the same way; where the period's offenses happened and the last twelve months as charts (AnalyticsCharts);
// then the activity map of the records the reader may open, on the street map where there is a map key (ActivityMap) and on
// a drawing of the agency's own boundaries otherwise (BeatMap), with type layers and a window, and
// the list of those records, which is the map's data view. A tile or a layer of a type the reader cannot read is absent
// and named (D11). Nothing refreshes on its own: each read is audited.
import { useEffect, useMemo, useRef, useState, type MutableRefObject, type ReactNode } from 'react';
import { useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';
import { Link as AriaLink } from 'react-aria-components';
import { Link, useNavigate } from '@tanstack/react-router';
import { ArrowRight, MapPin, RefreshCw } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { CheckboxField, SelectField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { areaLayersQuery } from '../../api/areaLayers';
import { ApiProblem } from '../../api/problems';
import { mapSettingsQuery } from '../../maps/mapSettings';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { reportKeys } from '../reports/api';
import { ActivityMap } from './ActivityMap';
import { AreaCountsChart, YearCharts } from './AnalyticsCharts';
import {
  analyticsHotSpotsQuery,
  analyticsKeys,
  type AnalyticsHotSpots,
  analyticsMapQuery,
  analyticsSummaryQuery,
  type AnalyticsMapMarker,
  type AnalyticsTile,
  type HotSpotCell,
} from './api';
import { periodLabels, periods, windowLabels, windows, type AnalyticsSearch } from './analyticsSearch';
import { BeatMap } from './BeatMap';
import { firstLayer, reports } from './charts';
import { cellKey, counted, recordsIn, windowDaysOf, windowFor } from './hotSpots';
import { markerTitle, recordPath, recordTypes, typeLabels, type MappedType } from './mapLabels';
import { comparison, figure, reportSearchOf, unitText } from './tiles';
import { standInTiles, standInWithheld, TilePlaces } from './placeholders';
import { useAreaShapes } from './useAreaShapes';
import styles from './analytics.module.css';

export function AnalyticsScreen({ search }: { search: AnalyticsSearch }) {
  const navigate = useNavigate({ from: '/analytics' });
  const user = useCurrentUser();
  const client = useQueryClient();
  const can = (permission: string) => hasPermission(user, permission);
  const { data: settings, error: settingsError } = useAgencySettings();
  const period = search.period ?? 'Last7Days';
  // The areas the count by area is of, kept while the period changes.
  const [areaLayer, setAreaLayer] = useState<string>();
  const summary = useQuery(analyticsSummaryQuery(period));
  // The figures and the count by area are of one period, so one "Refresh" reads both again.
  const refreshFigures = () => {
    void summary.refetch();
    void client.invalidateQueries({ queryKey: [...reportKeys.all, 'run', reports.offenses], type: 'active' });
  };

  useEffect(() => {
    document.title = 'Analytics — Authority Records';
  }, []);

  // The record types the summary's tiles come from, to hold their places while it is read.
  const reads = {
    incidents: can(Permissions.incidentRead),
    arrests: can(Permissions.arrestRead),
    citations: can(Permissions.citationRead),
    cases: can(Permissions.caseRead) && can(Permissions.incidentRead),
  };
  const meta = summary.data?.metadata;
  const asOf = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  return (
    <>
      <PageHeader
        eyebrow="Reports"
        title="Analytics"
        meta={
          meta ? `${periodLabels[period]}: ${formatDate(meta.from)} to ${formatDate(meta.to)}` : periodLabels[period]
        }
      />
      <p className={styles.note}>
        Counts include only the records you may open. Each figure says how it is counted, and links to the report that
        counts it the same way.
      </p>
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      <section aria-labelledby="analytics-figures" className={styles.section}>
        <div className={styles.sectionHeader}>
          <h2 id="analytics-figures" className={styles.sectionTitle}>
            The figures
          </h2>
          <div className={styles.controls}>
            <SelectField
              label="Period"
              options={periods.map((p) => ({ id: p, label: periodLabels[p] }))}
              selectedKey={period}
              onSelectionChange={(p) =>
                void navigate({
                  search: (prev: AnalyticsSearch) => ({
                    ...prev,
                    period: p === 'Last7Days' ? undefined : (p as AnalyticsSearch['period']),
                  }),
                  // The router starts a new address at the top of the page; a choice made on this page stays where it is.
                  resetScroll: false,
                })
              }
            />
            <Button variant="quiet" onPress={refreshFigures} isPending={summary.isFetching}>
              <RefreshCw aria-hidden="true" />
              Refresh
            </Button>
          </div>
        </div>
        {summary.error ? (
          <ProblemMessage error={summary.error} action="Could not load the figures" />
        ) : (
          <div aria-busy={summary.isFetching || undefined}>
            {summary.data ? (
              <p className={styles.figureNotes}>
                <span>As of {asOf(summary.data.metadata.asOfUtc)}</span>
                {summary.data.metadata.provisional && (
                  <span>Provisional: recent reports are still being written, reviewed and classified.</span>
                )}
              </p>
            ) : (
              <p role="status" className={styles.figureNotes}>
                <span>Counting…</span>
                {/* The room the line about provisional figures takes, which most periods that end today carry. */}
                <span className={styles.unseen} aria-hidden="true">
                  Provisional: recent reports are still being written, reviewed and classified.
                </span>
              </p>
            )}
            {summary.data?.metadata.refreshing && (
              <StatusMessage kind="info" title="The figures are being refreshed">
                Changes made in the last few minutes may not show yet.
              </StatusMessage>
            )}
            {summary.data ? (
              <NotIncluded items={summary.data.metadata.notIncluded ?? []} />
            ) : (
              <div className={styles.unseen} aria-hidden="true">
                <NotIncluded items={standInWithheld(reads)} />
              </div>
            )}
            {/* Beside each other on a wide screen, so the first screen holds the counts and where they happened. */}
            <div className={styles.figuresRow}>
              {summary.data ? (
                <ul className={styles.tiles}>
                  {summary.data.tiles.map((t) => (
                    <Tile key={t.key} tile={t} />
                  ))}
                </ul>
              ) : (
                <TilePlaces tiles={standInTiles(reads)} />
              )}
              <AreaCountsChart
                period={period}
                can={can}
                settings={settings}
                chosenLayer={areaLayer}
                onLayer={setAreaLayer}
              />
            </div>
          </div>
        )}
      </section>
      <YearCharts can={can} settings={settings} settingsFailed={!!settingsError && !settings} />
      {hasPermission(user, Permissions.locationRead) ? (
        <ActivitySection search={search} settings={settings} />
      ) : (
        <section aria-labelledby="analytics-map" className={styles.section}>
          <h2 id="analytics-map" className={styles.sectionTitle}>
            Activity map
          </h2>
          <p className={styles.note}>
            The activity map needs permission to read locations, which your role does not have.
          </p>
        </section>
      )}
    </>
  );
}

function Tile({ tile }: { tile: AnalyticsTile }) {
  const id = `tile-${tile.key}`;
  return (
    <li className={styles.tile} aria-labelledby={id}>
      <div className={styles.tileHead}>
        <h3 id={id} className={styles.tileTitle}>
          {tile.title}
        </h3>
        {tile.report && (
          <Link
            to="/reports/standard/$key"
            params={{ key: tile.report.key }}
            search={reportSearchOf(tile.report.parameters)}
            className={styles.tileLink}
            aria-label={`See the report for ${tile.title.toLowerCase()}`}
          >
            <span className={styles.tileLinkText}>Report</span>
            <ArrowRight aria-hidden="true" />
          </Link>
        )}
      </div>
      <p className={styles.tileValue}>
        <span className={styles.tileFigure}>{figure(tile.value)}</span> <span>{unitText(tile)}</span>
      </p>
      {(tile.priorPeriod || tile.samePeriodLastYear) && (
        <ul className={styles.tileComparisons}>
          {tile.priorPeriod && <li>{comparison('Prior period', tile.priorPeriod)}</li>}
          {tile.samePeriodLastYear && <li>{comparison('Same period last year', tile.samePeriodLastYear)}</li>}
        </ul>
      )}
      {!tile.priorPeriod && !tile.samePeriodLastYear && <p className={styles.tileNote}>Now, at the time of reading.</p>}
      <details className={styles.howCounted}>
        <summary>How this is counted</summary>
        <p>{tile.howCounted}</p>
      </details>
    </li>
  );
}

function NotIncluded({ items }: { items: { what: string; reason: string }[] }) {
  if (items.length === 0) return null;
  return (
    <StatusMessage kind="warning" title="Not included">
      <ul className={styles.plainList}>
        {items.map((n) => (
          <li key={n.what}>
            {n.what}: {n.reason}
          </li>
        ))}
      </ul>
    </StatusMessage>
  );
}

function ActivitySection({ search, settings }: { search: AnalyticsSearch; settings: AgencySettings | undefined }) {
  const client = useQueryClient();
  const navigate = useNavigate({ from: '/analytics' });
  // The router starts a new address at the top of the page. This section is far below it, so a tick or a new page of the
  // list must not (owner, 27 December 2026: the heat map's checkbox took the reader to another spot on the page).
  const changeSearch = (change: Partial<AnalyticsSearch>) =>
    void navigate({ search: (prev: AnalyticsSearch) => ({ ...prev, ...change }), resetScroll: false });
  const window = search.window ?? 'Last7Days';
  // The heat map (roadmap 2.8): its own read, made only once it is switched on, since each read is audited. It needs
  // none of the points, so while it is on they are not read, and a points map too large to show does not hide it.
  const [heat, setHeat] = useState(false);
  // Incidents only, unless arrests or citations are added: they are police-initiated, so they show where police were.
  const [withArrests, setWithArrests] = useState(false);
  const [withCitations, setWithCitations] = useState(false);
  const hot = useQuery(analyticsHotSpotsQuery(heat, withArrests, withCitations));
  const map = useQuery({ ...analyticsMapQuery(window), enabled: !heat });
  // The window of the records on screen: the previous one's stay, marked busy, while another's are read.
  const shownWindow = map.data?.window ?? window;
  const { data: mapSettings, error: mapSettingsError, isLoading: awaitingMapSettings } = useQuery(mapSettingsQuery);
  // With a key, Google's street map opens with the page, the agency's boundaries (its beats, where it has them) drawn on
  // it: one map load for each opening of the page. Without one, or where the reader closes it or it cannot load, the
  // records are drawn over the boundaries alone, which needs no key and sends nothing to anybody.
  const areaLayers = useQuery(areaLayersQuery);
  const outline = firstLayer(areaLayers.data ?? []);
  const { shapes: outlines, state: outlineState } = useAreaShapes(outline, true);
  // Until it is known whether there is a map key and a drawing, neither map shows: one would replace the other.
  const awaitingMap = awaitingMapSettings || areaLayers.isLoading || outlineState === 'loading';
  const noOutlines =
    (areaLayers.error && !areaLayers.data) || outlineState === 'failed'
      ? "The agency's boundaries could not be read"
      : outline && outlineState === 'too-many'
        ? `${outline.name} has too many areas to draw`
        : outline
          ? `${outline.name} has no boundaries to draw`
          : 'The agency has no boundaries to draw';
  const [onStreets, setOnStreets] = useState(true);
  const [streetFailure, setStreetFailure] = useState<string>();
  const [hidden, setHidden] = useState<MappedType[]>([]);
  // What the points map shows; none while the heat map is on.
  const points = heat ? undefined : map.data;
  // The records at the marker last chosen on the map, listed with their links.
  const [chosen, setChosen] = useState<AnalyticsMapMarker[]>([]);
  const all = useMemo(() => map.data?.markers ?? [], [map.data]);
  // Counts the choices made on a map, so that choosing the same place again brings its list back into view.
  const [press, setPress] = useState(0);
  // Set by a choice and cleared by the list it brings into view: a list shown again for another reason, as after a
  // layer is put back, must not take the focus from the control just used.
  const bringIntoViewRef = useRef(false);
  const choose = (records: AnalyticsMapMarker[]) => {
    bringIntoViewRef.current = true;
    setChosen(records);
    setPress((n) => n + 1);
  };
  // The square last chosen on the heat map, while the squares on screen still hold it: its records are listed.
  const [square, setSquare] = useState<string>();
  const chosenCell = heat ? hot.data?.cells.find((c) => cellKey(c) === square) : undefined;
  const chooseSquare = (c: HotSpotCell) => {
    bringIntoViewRef.current = true;
    setSquare(cellKey(c));
    setPress((n) => n + 1);
  };
  // The squares, and with them the records of the one chosen, so the two are of one moment.
  const refreshSquares = () => {
    void hot.refetch();
    // The other answers held are of an earlier moment: beside a newer count, one of fewer kinds could show more.
    client.removeQueries({ queryKey: analyticsKeys.allHotSpots, type: 'inactive' });
    if (chosenCell && hot.data)
      void client.invalidateQueries({ queryKey: analyticsKeys.map(windowFor(hot.data.windowDays)), type: 'active' });
  };
  // One array while the points and layers are the same, so the map redraws only when they change.
  const shown = useMemo(() => all.filter((m) => !hidden.includes(m.recordType as MappedType)), [all, hidden]);
  // A choice holds only records still shown: not one of a layer now hidden, or of another window.
  const chosenShown = chosen.filter((c) =>
    shown.some((m) => m.recordType === c.recordType && m.recordId === c.recordId),
  );
  const page = search.page ?? 1;
  const size = search.size ?? 50;
  const pageRows = shown.slice((page - 1) * size, page * size);
  const layers = recordTypes.filter((t) => !map.data?.notIncluded.some((n) => n.what === typeLabels[t]));

  const when = (m: AnalyticsMapMarker) =>
    m.dateEstimated
      ? `${formatDate(m.date)}, reported or entered (when it occurred is unknown)`
      : m.atUtc && settings
        ? formatInstant(utcInstant(m.atUtc), settings.timeZoneId, settings.timeDisplayFormat)
        : `${formatDate(m.date)}, time not entered`;

  const columns: DataColumn<AnalyticsMapMarker>[] = [
    { id: 'record', header: 'Record', isRowHeader: true, phone: 'title', cell: (m) => markerTitle(m) },
    { id: 'when', header: 'When', cell: when },
    {
      id: 'where',
      header: 'Coordinates',
      cell: (m) => (
        <span className={styles.mono}>
          {m.lat.toFixed(5)}, {m.lng.toFixed(5)}
        </span>
      ),
    },
  ];

  return (
    <section aria-labelledby="analytics-map" className={styles.section}>
      <div className={styles.sectionHeader}>
        <h2 id="analytics-map" className={styles.sectionTitle}>
          Activity map
        </h2>
        <div className={styles.controls}>
          {heat ? (
            // The squares' days are the agency's setting: said where the window was, which also keeps the checkbox under
            // it from moving as it is ticked.
            <p className={`${styles.window} ${styles.fixedWindow}`}>
              <span className={styles.fixedWindowLabel}>Window</span>{' '}
              <span className={styles.fixedWindowDays}>
                {hot.data ? lastDays(hot.data.windowDays) : hot.error ? 'Not counted' : 'Counting…'}
              </span>
            </p>
          ) : (
            <SelectField
              label="Window"
              className={styles.window}
              options={windows.map((w) => ({ id: w, label: windowLabels[w] }))}
              selectedKey={window}
              onSelectionChange={(w) =>
                changeSearch({
                  window: w === 'Last7Days' ? undefined : (w as AnalyticsSearch['window']),
                  page: undefined,
                })
              }
            />
          )}
          <Button
            variant="quiet"
            onPress={() => (heat ? refreshSquares() : void map.refetch())}
            isPending={heat ? hot.isFetching : map.isFetching}
          >
            <RefreshCw aria-hidden="true" />
            Refresh
          </Button>
        </div>
      </div>
      <CheckboxField
        label="Heat map (hot spots)"
        isSelected={heat}
        onChange={(on) => {
          setHeat(on);
          setSquare(undefined);
          // The squares and the records are paged apart: a page left over from one may be past the end of the other.
          changeSearch({ page: undefined });
        }}
      />
      {!heat && (
        <p className={styles.note}>
          Reportable incidents, arrests and citations you may open, at their locations. Drafts and voided records are
          never mapped, nor a record whose location has no coordinates.
          {shownWindow === 'Last24Hours'
            ? ' The last 24 hours place each record by its time; one with no time entered is left out.'
            : ' Each record is placed by its own date.'}
        </p>
      )}
      {heat && (
        <>
          <fieldset className={styles.layers}>
            <legend>Also count</legend>
            <CheckboxField label="Arrests" isSelected={withArrests} onChange={setWithArrests} />
            <CheckboxField label="Citations" isSelected={withCitations} onChange={setWithCitations} />
          </fieldset>
          {hot.data && hot.data.cells.length > 0 && (
            <HeatHint hot={hot.data} hasMap={!!mapSettings?.mapsApiKey || !!outlines} />
          )}
          {(withArrests || withCitations) && (
            <p className={styles.note}>
              Arrests and citations are police-initiated: they show where police were as much as where harm occurred.
            </p>
          )}
        </>
      )}
      <div className={styles.activity} aria-busy={(heat ? hot.isFetching : !!points && map.isFetching) || undefined}>
        {!heat && map.error ? (
          <ProblemMessage error={map.error} action="Could not load the activity map" />
        ) : !heat && !points ? (
          <p role="status" className={styles.note}>
            Loading the map's records…
          </p>
        ) : (
          <>
            {points?.refreshing && (
              <StatusMessage kind="info" title="The figures are being refreshed">
                Changes made in the last few minutes may not show yet.
              </StatusMessage>
            )}
            {points && <NotIncluded items={points.notIncluded} />}
            {points && (
              <fieldset className={styles.layers}>
                <legend>Show</legend>
                {layers.map((t) => (
                  <CheckboxField
                    key={t}
                    label={`${typeLabels[t]} (${all.filter((m) => m.recordType === t).length.toLocaleString()})`}
                    isSelected={!hidden.includes(t)}
                    onChange={(on) => {
                      setHidden((h) => (on ? h.filter((x) => x !== t) : [...h, t]));
                      changeSearch({ page: undefined });
                    }}
                  />
                ))}
              </fieldset>
            )}
            {points && (
              <p className={styles.note}>
                {formatDate(points.from)} to {formatDate(points.to)} · {shown.length.toLocaleString()}{' '}
                {shown.length === 1 ? 'record' : 'records'} · as of{' '}
                {settings
                  ? formatInstant(utcInstant(points.asOfUtc), settings.timeZoneId, settings.timeDisplayFormat)
                  : '…'}
              </p>
            )}
            {awaitingMap ? (
              <p role="status" className={styles.note}>
                Loading the map…
              </p>
            ) : mapSettings?.mapsApiKey && (onStreets || !outlines) ? (
              <ActivityMap
                apiKey={mapSettings.mapsApiKey}
                start={{ lat: mapSettings.startLatitude, lng: mapSettings.startLongitude }}
                areas={outlines}
                markers={heat ? noMarkers : shown}
                heat={heat ? (hot.data?.cells ?? noCells) : undefined}
                chosenCell={chosenCell}
                label={
                  heat
                    ? hot.data
                      ? `Heat map of ${squaresText(hot.data.cells.length)}`
                      : 'Heat map'
                    : `Map of ${shown.length.toLocaleString()} ${shown.length === 1 ? 'record' : 'records'}, ${windowLabels[shownWindow].toLowerCase()}`
                }
                // The window the records shown are of: the map refits once the new window's records come. The squares are
                // fitted once, when the first of them come: counting another kind must not undo the reader's own zoom.
                fitKey={heat ? (hot.data?.cells.length ? 'heat:squares' : 'heat') : (points?.window ?? window)}
                onSelect={choose}
                onSelectCell={chooseSquare}
                instead={
                  outlines
                    ? {
                        onClosed: () => setOnStreets(false),
                        onFailed: (reason) => {
                          setStreetFailure(reason);
                          setOnStreets(false);
                        },
                        closeLabel: 'Show the drawing',
                      }
                    : undefined
                }
              />
            ) : outlines && outline ? (
              <>
                {streetFailure !== undefined && (
                  <StatusMessage kind="warning" title="The street map is not available">
                    {streetFailure} The drawing below shows the same {heat ? 'squares' : 'records'}.
                  </StatusMessage>
                )}
                {/* The drawing stays while the squares are read, empty, so the page keeps its height: the list's place says
                    they are loading, or failed. */}
                <BeatMap
                  areas={outlines}
                  markers={heat ? noMarkers : shown}
                  heat={heat ? (hot.data?.cells ?? noCells) : undefined}
                  label={
                    heat
                      ? hot.data
                        ? `Drawing of ${squaresText(hot.data.cells.length)} over ${outline.name}`
                        : `Drawing of ${outline.name}`
                      : `Drawing of ${shown.length.toLocaleString()} ${shown.length === 1 ? 'record' : 'records'}, ${windowLabels[shownWindow].toLowerCase()}, over ${outline.name}`
                  }
                  onSelect={choose}
                  chosenCell={chosenCell}
                  onSelectCell={chooseSquare}
                />
                {mapSettings?.mapsApiKey && (
                  <Button
                    variant="quiet"
                    onPress={() => {
                      setStreetFailure(undefined);
                      setOnStreets(true);
                    }}
                  >
                    <MapPin aria-hidden="true" />
                    Show on the street map
                  </Button>
                )}
              </>
            ) : mapSettingsError ? (
              <p className={styles.note}>
                The map settings could not be read, so the {heat ? 'squares are' : 'records are'} listed without a map.
              </p>
            ) : (
              mapSettings && (
                <p className={styles.note}>
                  {noOutlines}, and this jurisdiction has no map key, so the {heat ? 'squares are' : 'records are'}{' '}
                  listed without a map.
                </p>
              )
            )}
            {heat ? (
              <>
                {chosenCell && hot.data && (
                  <SquareRecords
                    // Listed anew when another kind is counted, so records read before the squares are read again.
                    key={`${cellKey(chosenCell)}:${press}:${hot.data.includesArrests}:${hot.data.includesCitations}`}
                    cell={chosenCell}
                    hot={hot.data}
                    countedAt={hot.dataUpdatedAt}
                    when={when}
                    bringIntoViewRef={bringIntoViewRef}
                  />
                )}
                <HotSpotPanel
                  hot={hot}
                  settings={settings}
                  search={search}
                  changeSearch={changeSearch}
                  alsoCounting={withArrests || withCitations}
                  onSelectCell={chooseSquare}
                />
              </>
            ) : (
              <>
                {chosenShown.length > 0 && (
                  <ChosenRecords
                    key={press}
                    title={
                      chosenShown.length === 1
                        ? 'The record chosen on the map'
                        : `${chosenShown.length} records ${samePlace(chosenShown) ? 'at' : 'near'} the place chosen`
                    }
                    records={chosenShown}
                    when={when}
                    bringIntoViewRef={bringIntoViewRef}
                  />
                )}
                <div className={styles.listCard}>
                  <DataTable
                    label={`Records on the activity map, ${windowLabels[shownWindow].toLowerCase()}`}
                    columns={columns}
                    rows={pageRows}
                    rowKey={(m) => `${m.recordType}:${m.recordId}`}
                    rowHref={(m) => `/app/${recordPath(m.recordType)}/${m.recordId}`}
                    empty="No records to map in this window."
                  />
                  {shown.length > 0 && (
                    <Pager
                      label="Records on the activity map pages"
                      page={page}
                      pageSize={size}
                      totalCount={shown.length}
                      onPageChange={(p) => changeSearch({ page: p })}
                      onPageSizeChange={(n) => changeSearch({ size: n, page: undefined })}
                    />
                  )}
                </div>
              </>
            )}
          </>
        )}
      </div>
    </section>
  );
}

/** "Last 90 days", as the activity map's own windows are named. */
const lastDays = (days: number) => `Last ${days.toLocaleString()} days`;

const squaresText = (n: number) => `${n.toLocaleString()} hot-spot ${n === 1 ? 'square' : 'squares'}`;

/** What a square is, what its number counts and what pressing it does, before the map that draws them. */
function HeatHint({ hot, hasMap }: { hot: AnalyticsHotSpots; hasMap: boolean }) {
  const onlyIncidents = !hot.includesArrests && !hot.includesCitations;
  return (
    <p className={styles.note}>
      The number in a square is how many {onlyIncidents ? 'incidents' : 'records'} it held in the last{' '}
      {hot.windowDays.toLocaleString()} days
      {hasMap
        ? '; a darker square held more. Press a square to list them.'
        : '. Press the button beside a square to list them.'}
    </p>
  );
}

/** How many of the records chosen are listed before "Show all". */
const firstRecords = 20;

/** The records chosen on a map, with their links, brought into view when the choice is made. */
function ChosenRecords({
  title,
  records,
  when,
  bringIntoViewRef,
  ready = true,
  children,
}: {
  title: string;
  records: readonly AnalyticsMapMarker[];
  when: (m: AnalyticsMapMarker) => string;
  /** True while a choice has yet to be brought into view. */
  bringIntoViewRef: MutableRefObject<boolean>;
  /** False while the records are still being read: the list is brought into view again when they come. */
  ready?: boolean;
  children?: ReactNode;
}) {
  const section = useRef<HTMLElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const [all, setAll] = useState(false);
  // The list may be below the fold of the map that was pressed: without this, a press seems to do nothing.
  useEffect(() => {
    if (bringIntoViewRef.current) heading.current?.focus({ preventScroll: true });
  }, [bringIntoViewRef]);
  // The whole list where it fits, so as much of the map as can stays above it, else its top.
  useEffect(() => {
    if (!bringIntoViewRef.current) return;
    section.current?.scrollIntoView?.({ block: 'nearest' });
    if (ready) bringIntoViewRef.current = false;
  }, [bringIntoViewRef, ready]);
  return (
    <section ref={section} className={styles.chosen} aria-labelledby="analytics-chosen">
      <h3 id="analytics-chosen" ref={heading} tabIndex={-1}>
        {title}
      </h3>
      {children}
      {records.length > 0 && (
        <ul>
          {(all ? records : records.slice(0, firstRecords)).map((m) => (
            <li key={`${m.recordType}:${m.recordId}`}>
              <AriaLink href={`/app/${recordPath(m.recordType)}/${m.recordId}`}>{markerTitle(m)}</AriaLink> · {when(m)}
            </li>
          ))}
        </ul>
      )}
      {!all && records.length > firstRecords && (
        <Button variant="quiet" onPress={() => setAll(true)}>
          Show all {records.length.toLocaleString()}
        </Button>
      )}
    </section>
  );
}

/**
 * The records of the hot-spot square chosen: read as the activity map's own points, over the shortest of its windows that
 * holds the squares' days, only once a square is chosen (the read is audited as a List naming them).
 */
function SquareRecords({
  cell,
  hot,
  countedAt,
  when,
  bringIntoViewRef,
}: {
  cell: HotSpotCell;
  hot: AnalyticsHotSpots;
  /** When the squares were read, so that records read before them are read again. */
  countedAt: number;
  when: (m: AnalyticsMapMarker) => string;
  bringIntoViewRef: MutableRefObject<boolean>;
}) {
  const window = windowFor(hot.windowDays);
  const read = useQuery({
    ...analyticsMapQuery(window),
    refetchOnMount: (query) => (query.state.dataUpdatedAt < countedAt ? 'always' : false),
  });
  // Another window's records may stand in while this one's are read, and records read before the squares were counted
  // may be on their way to being replaced: neither is this square's.
  const older = read.isFetching && read.dataUpdatedAt < countedAt;
  const data = read.data?.window === window && !older ? read.data : undefined;
  const records = useMemo(() => (data ? recordsIn(cell, hot, data.markers) : []), [cell, hot, data]);
  const onlyIncidents = !hot.includesArrests && !hot.includesCitations;
  const cutShort = data !== undefined && data.from > hot.from;
  return (
    <ChosenRecords
      title={`${counted(cell.count, onlyIncidents)} in the square chosen, ${formatDate(hot.from)} to ${formatDate(hot.to)}`}
      records={records}
      when={when}
      bringIntoViewRef={bringIntoViewRef}
      ready={data !== undefined || read.error !== null}
    >
      {read.error instanceof ApiProblem && read.error.code === 'report-too-large' ? (
        // The map's own refusal says to choose a shorter window, and the squares have none to choose here.
        <p role="alert" className={styles.note}>
          The square's records cannot be listed: the last {windowDaysOf(window)} days hold more records than the map can
          list at once. The number in the square still counts them.
        </p>
      ) : read.error ? (
        <ProblemMessage error={read.error} action="Could not list the square's records" />
      ) : !data ? (
        <p role="status" className={styles.note}>
          Loading the square's records…
        </p>
      ) : (
        records.length !== cell.count && (
          <p className={styles.note}>
            {cutShort
              ? `The list goes back to ${formatDate(data.from)}: it holds ${counted(records.length, onlyIncidents)}.`
              : `The list holds ${counted(records.length, onlyIncidents)}: records changed since the squares were counted. Refresh counts them again.`}
          </p>
        )
      )}
    </ChosenRecords>
  );
}

function HotSpotPanel({
  hot,
  settings,
  search,
  changeSearch,
  alsoCounting,
  onSelectCell,
}: {
  hot: UseQueryResult<AnalyticsHotSpots>;
  settings: AgencySettings | undefined;
  search: AnalyticsSearch;
  changeSearch: (change: Partial<AnalyticsSearch>) => void;
  /** Arrests or citations are asked for too: a count refused for them may answer without. */
  alsoCounting: boolean;
  onSelectCell: (cell: HotSpotCell) => void;
}) {
  const page = search.page ?? 1;
  const size = search.size ?? 50;
  const cells = hot.data?.cells ?? [];
  const onlyIncidents = !hot.data?.includesArrests && !hot.data?.includesCitations;
  // Squares often hold the same count: each button is told apart by its square's corners.
  const cornersId = (c: HotSpotCell) => `analytics-square-${cellKey(c)}`;
  const columns: DataColumn<HotSpotCell>[] = [
    { id: 'count', header: 'Records', isRowHeader: true, phone: 'title', cell: (c) => c.count.toLocaleString() },
    {
      id: 'where',
      header: 'Square (south-west to north-east corner)',
      cell: (c) => (
        <span id={cornersId(c)} className={styles.mono}>
          {c.south.toFixed(5)}, {c.west.toFixed(5)} to {c.north.toFixed(5)}, {c.east.toFixed(5)}
        </span>
      ),
    },
    {
      id: 'list',
      header: 'Its records',
      wraps: true,
      cell: (c) => (
        <Button variant="quiet" aria-describedby={cornersId(c)} onPress={() => onSelectCell(c)}>
          List the {counted(c.count, onlyIncidents)}
        </Button>
      ),
    },
  ];
  if (hot.error)
    return (
      <>
        <ProblemMessage error={hot.error} action="Could not load the heat map" />
        {alsoCounting && (
          <p className={styles.note}>To see the squares of incidents alone, untick Arrests and Citations.</p>
        )}
      </>
    );
  if (!hot.data)
    return (
      <p role="status" className={styles.note}>
        Loading the heat map…
      </p>
    );
  const d = hot.data;
  return (
    <section className={styles.chosen} aria-labelledby="analytics-heat" aria-busy={hot.isFetching || undefined}>
      <h3 id="analytics-heat">Hot spots</h3>
      {d.refreshing && (
        <StatusMessage kind="info" title="The figures are being refreshed">
          Changes made in the last few minutes may not show yet.
        </StatusMessage>
      )}
      <NotIncluded items={d.notIncluded} />
      {cells.length === 0 && (
        <StatusMessage kind="info" title="No hot spots to show">
          {`No square of about ${d.cellMeters.toLocaleString()} m held ${d.minimumCount.toLocaleString()} or more ${onlyIncidents ? 'incidents' : 'records'} from ${formatDate(d.from)} to ${formatDate(d.to)}.`}
          {d.cellsSuppressed > 0 &&
            ` ${d.cellsSuppressed.toLocaleString()} ${d.cellsSuppressed === 1 ? 'square' : 'squares'} held fewer and ${d.cellsSuppressed === 1 ? 'is' : 'are'} left out, so that no square points at one home.`}{' '}
          An administrator can choose larger squares or more days in the agency's settings, under Maps.
        </StatusMessage>
      )}
      <details className={styles.howCounted}>
        <summary>How this is counted</summary>
        <p>
          {d.unit}. {d.dateField}. {d.howCounted}
        </p>
      </details>
      <p className={styles.note}>
        {formatDate(d.from)} to {formatDate(d.to)} · squares of about {d.cellMeters.toLocaleString()} m ·{' '}
        {/* Read out when another kind is counted: the squares change in place, with no loading message between. */}
        <span role="status">
          {d.recordsInCells.toLocaleString()} {d.recordsInCells === 1 ? 'record' : 'records'} in{' '}
          {cells.length.toLocaleString()} {cells.length === 1 ? 'square' : 'squares'} of at least{' '}
          {d.minimumCount.toLocaleString()}
        </span>{' '}
        · {d.cellsSuppressed.toLocaleString()} {d.cellsSuppressed === 1 ? 'square' : 'squares'} held too few to show ·{' '}
        {d.recordsWithoutCoordinates.toLocaleString()}{' '}
        {d.recordsWithoutCoordinates === 1 ? 'record has' : 'records have'} no place on the map · as of{' '}
        {settings ? formatInstant(utcInstant(d.asOfUtc), settings.timeZoneId, settings.timeDisplayFormat) : '…'}
      </p>
      {cells.length > 0 && (
        <div className={styles.listCard}>
          <DataTable
            label="Hot-spot squares, most records first"
            columns={columns}
            rows={cells.slice((page - 1) * size, page * size)}
            rowKey={(c) => `${c.south},${c.west}`}
            empty="No square holds enough records to show."
          />
          <Pager
            label="Hot-spot squares pages"
            page={page}
            pageSize={size}
            totalCount={cells.length}
            onPageChange={(p) => changeSearch({ page: p })}
            onPageSizeChange={(n) => changeSearch({ size: n, page: undefined })}
          />
        </div>
      )}
    </section>
  );
}

/** Whether the records are all at one point (one address), as a street map's mark holds; the drawing's mark may hold neighbors. */
const samePlace = (markers: readonly AnalyticsMapMarker[]) =>
  markers.every((m) => m.lat === markers[0]?.lat && m.lng === markers[0]?.lng);

// Stable empty lists, so the map's drawing effect does not rerun on every render while the heat map loads.
const noMarkers: AnalyticsMapMarker[] = [];
const noCells: HotSpotCell[] = [];

const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** "Nov 25, 2026" for an agency-local date. */
function formatDate(value: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(value);
  return m ? `${months[Number(m[2]) - 1]} ${Number(m[3])}, ${m[1]}` : value;
}
