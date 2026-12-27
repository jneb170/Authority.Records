// The analytics page (roadmap 1.21, D20 and D21; spec "UI (React)", /app/analytics): the agency-wide counts as defined
// measures, for 7 days (the default), 28 days, the month or the year to date, each with the prior period and the same
// period last year, its unit, period, as-of time and "How this is counted", and a link to the standard report that
// counts it the same way; where the period's offenses happened and the last twelve months as charts (AnalyticsCharts);
// then the activity map of the records the reader may open, drawn over the agency's own boundaries (BeatMap) and, with a
// map key, on the street map from a button, with type layers and a window, and
// the list of those records, which is the map's data view. A tile or a layer of a type the reader cannot read is absent
// and named (D11). Nothing refreshes on its own: each read is audited.
import { useEffect, useMemo, useState } from 'react';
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
import { mapSettingsQuery } from '../../maps/mapSettings';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { reportKeys } from '../reports/api';
import { ActivityMap } from './ActivityMap';
import { AreaCountsChart, YearCharts } from './AnalyticsCharts';
import {
  analyticsHotSpotsQuery,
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
import { markerTitle, recordPath, recordTypes, typeLabels, type MappedType } from './mapLabels';
import { comparison, figure, reportSearchOf, unitText } from './tiles';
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
        ) : !summary.data ? (
          <p role="status" className={styles.note}>
            Counting…
          </p>
        ) : (
          <div aria-busy={summary.isFetching || undefined}>
            <p className={styles.figureNotes}>
              <span>As of {asOf(summary.data.metadata.asOfUtc)}</span>
              {summary.data.metadata.provisional && (
                <span>Provisional: recent reports are still being written, reviewed and classified.</span>
              )}
            </p>
            {summary.data.metadata.refreshing && (
              <StatusMessage kind="info" title="The figures are being refreshed">
                Changes made in the last few minutes may not show yet.
              </StatusMessage>
            )}
            <NotIncluded items={summary.data.metadata.notIncluded ?? []} />
            {/* Beside each other on a wide screen, so the first screen holds the counts and where they happened. */}
            <div className={styles.figuresRow}>
              <ul className={styles.tiles}>
                {summary.data.tiles.map((t) => (
                  <Tile key={t.key} tile={t} />
                ))}
              </ul>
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
      <YearCharts can={can} settings={settings} />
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
  const navigate = useNavigate({ from: '/analytics' });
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
  const { data: mapSettings, error: mapSettingsError } = useQuery(mapSettingsQuery);
  // The records are drawn first over the agency's own boundaries (its beats, where it has them): that needs no key and
  // sends nothing to anybody. With a key, Google's street map opens from a button, as on the boundaries' own page.
  const areaLayers = useQuery(areaLayersQuery);
  const outline = firstLayer(areaLayers.data ?? []);
  const { shapes: outlines, state: outlineState } = useAreaShapes(outline, true);
  // Until it is known whether there is a drawing, neither it nor the street map is offered: one would replace the other.
  const awaitingOutlines = areaLayers.isLoading || outlineState === 'loading';
  const noOutlines =
    (areaLayers.error && !areaLayers.data) || outlineState === 'failed'
      ? "The agency's boundaries could not be read"
      : outline && outlineState === 'too-many'
        ? `${outline.name} has too many areas to draw`
        : outline
          ? `${outline.name} has no boundaries to draw`
          : 'The agency has no boundaries to draw';
  const [onStreets, setOnStreets] = useState(false);
  const [hidden, setHidden] = useState<MappedType[]>([]);
  // What the points map shows; none while the heat map is on.
  const points = heat ? undefined : map.data;
  // The records at the marker last chosen on the map, listed with their links.
  const [chosen, setChosen] = useState<AnalyticsMapMarker[]>([]);
  const all = useMemo(() => map.data?.markers ?? [], [map.data]);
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
          {!heat && (
            <SelectField
              label="Window"
              options={windows.map((w) => ({ id: w, label: windowLabels[w] }))}
              selectedKey={window}
              onSelectionChange={(w) =>
                void navigate({
                  search: (prev: AnalyticsSearch) => ({
                    ...prev,
                    window: w === 'Last7Days' ? undefined : (w as AnalyticsSearch['window']),
                    page: undefined,
                  }),
                })
              }
            />
          )}
          <Button
            variant="quiet"
            onPress={() => void (heat ? hot.refetch() : map.refetch())}
            isPending={heat ? hot.isFetching : map.isFetching}
          >
            <RefreshCw aria-hidden="true" />
            Refresh
          </Button>
        </div>
      </div>
      {!heat && (
        <p className={styles.note}>
          Reportable incidents, arrests and citations you may open, at their locations. Drafts and voided records are
          never mapped, nor a record whose location has no coordinates.
          {shownWindow === 'Last24Hours'
            ? ' The last 24 hours place each record by its time; one with no time entered is left out.'
            : ' Each record is placed by its own date.'}
        </p>
      )}
      <CheckboxField
        label="Heat map (hot spots)"
        isSelected={heat}
        onChange={(on) => {
          setHeat(on);
          // The squares and the records are paged apart: a page left over from one may be past the end of the other.
          void navigate({ search: (prev: AnalyticsSearch) => ({ ...prev, page: undefined }) });
        }}
      />
      {heat && (
        <>
          <fieldset className={styles.layers}>
            <legend>Also count</legend>
            <CheckboxField label="Arrests" isSelected={withArrests} onChange={setWithArrests} />
            <CheckboxField label="Citations" isSelected={withCitations} onChange={setWithCitations} />
          </fieldset>
          <p className={styles.note}>
            The heat map counts incidents you may open over the agency's own window, and arrests or citations too when
            ticked, so the layers and the window above do not apply to it.
          </p>
          {(withArrests || withCitations) && !hot.data && (
            // The server's own text, with this caveat, comes with the squares: it is not left out while they load or fail.
            <p className={styles.note}>
              Arrests and citations are police-initiated: they show where police were as much as where harm occurred.
            </p>
          )}
        </>
      )}
      {!heat && map.error ? (
        <ProblemMessage error={map.error} action="Could not load the activity map" />
      ) : !heat && !points ? (
        <p role="status" className={styles.note}>
          Loading the map's records…
        </p>
      ) : (
        <div aria-busy={(heat ? hot.isFetching : map.isFetching) || undefined}>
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
                    void navigate({ search: (prev: AnalyticsSearch) => ({ ...prev, page: undefined }) });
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
          {awaitingOutlines && !onStreets ? (
            <p role="status" className={styles.note}>
              Loading the boundaries…
            </p>
          ) : mapSettings?.mapsApiKey && (onStreets || !outlines) ? (
            <ActivityMap
              apiKey={mapSettings.mapsApiKey}
              start={{ lat: mapSettings.startLatitude, lng: mapSettings.startLongitude }}
              markers={heat ? noMarkers : shown}
              heat={heat ? (hot.data?.cells ?? noCells) : undefined}
              label={
                heat
                  ? `Heat map of ${(hot.data?.cells.length ?? 0).toLocaleString()} squares`
                  : `Map of ${shown.length.toLocaleString()} ${shown.length === 1 ? 'record' : 'records'}, ${windowLabels[shownWindow].toLowerCase()}`
              }
              // The window the records shown are of: the map refits once the new window's records come.
              fitKey={heat ? `heat:${hot.data?.asOfUtc ?? ''}` : (points?.window ?? window)}
              onSelect={setChosen}
              opened={outlines ? { onClosed: () => setOnStreets(false), closeLabel: 'Show the drawing' } : undefined}
            />
          ) : outlines && outline ? (
            <>
              {/* The squares are drawn once they are read: until then the list's place says they are loading, or failed. */}
              {(!heat || hot.data) && (
                <BeatMap
                  areas={outlines}
                  markers={heat ? noMarkers : shown}
                  heat={heat ? (hot.data?.cells ?? noCells) : undefined}
                  label={
                    heat
                      ? `Drawing of ${squaresText(hot.data?.cells.length ?? 0)} over ${outline.name}`
                      : `Drawing of ${shown.length.toLocaleString()} ${shown.length === 1 ? 'record' : 'records'}, ${windowLabels[shownWindow].toLowerCase()}, over ${outline.name}`
                  }
                  onSelect={setChosen}
                />
              )}
              {mapSettings?.mapsApiKey && (
                <Button variant="quiet" onPress={() => setOnStreets(true)}>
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
                {noOutlines}, and this jurisdiction has no map key, so the {heat ? 'squares are' : 'records are'} listed
                without a map.
              </p>
            )
          )}
          {heat ? (
            <HotSpotPanel hot={hot} settings={settings} search={search} />
          ) : (
            <>
              {chosenShown.length > 0 && (
                <section className={styles.chosen} aria-labelledby="analytics-chosen">
                  <h3 id="analytics-chosen">
                    {chosenShown.length === 1
                      ? 'The record chosen on the map'
                      : `${chosenShown.length} records ${samePlace(chosenShown) ? 'at' : 'near'} the place chosen`}
                  </h3>
                  <ul>
                    {chosenShown.map((m) => (
                      <li key={`${m.recordType}:${m.recordId}`}>
                        <AriaLink href={`/app/${recordPath(m.recordType)}/${m.recordId}`}>{markerTitle(m)}</AriaLink> ·{' '}
                        {when(m)}
                      </li>
                    ))}
                  </ul>
                </section>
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
                    onPageChange={(p) => void navigate({ search: (prev: AnalyticsSearch) => ({ ...prev, page: p }) })}
                    onPageSizeChange={(n) =>
                      void navigate({ search: (prev: AnalyticsSearch) => ({ ...prev, size: n, page: undefined }) })
                    }
                  />
                )}
              </div>
            </>
          )}
        </div>
      )}
    </section>
  );
}

const squaresText = (n: number) => `${n.toLocaleString()} hot-spot ${n === 1 ? 'square' : 'squares'}`;

function HotSpotPanel({
  hot,
  settings,
  search,
}: {
  hot: UseQueryResult<AnalyticsHotSpots>;
  settings: AgencySettings | undefined;
  search: AnalyticsSearch;
}) {
  const navigate = useNavigate({ from: '/analytics' });
  const page = search.page ?? 1;
  const size = search.size ?? 50;
  const cells = hot.data?.cells ?? [];
  const columns: DataColumn<HotSpotCell>[] = [
    { id: 'count', header: 'Records', isRowHeader: true, phone: 'title', cell: (c) => c.count.toLocaleString() },
    {
      id: 'where',
      header: 'Square (south-west to north-east corner)',
      cell: (c) => (
        <span className={styles.mono}>
          {c.south.toFixed(5)}, {c.west.toFixed(5)} to {c.north.toFixed(5)}, {c.east.toFixed(5)}
        </span>
      ),
    },
  ];
  if (hot.error) return <ProblemMessage error={hot.error} action="Could not load the heat map" />;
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
      <p className={styles.note}>
        {d.unit}. {d.dateField}. {d.howCounted}
      </p>
      <p className={styles.note}>
        {formatDate(d.from)} to {formatDate(d.to)} · squares of about {d.cellMeters.toLocaleString()} m ·{' '}
        {d.recordsInCells.toLocaleString()} {d.recordsInCells === 1 ? 'record' : 'records'} in{' '}
        {cells.length.toLocaleString()} {cells.length === 1 ? 'square' : 'squares'} of at least{' '}
        {d.minimumCount.toLocaleString()} · {d.cellsSuppressed.toLocaleString()}{' '}
        {d.cellsSuppressed === 1 ? 'square' : 'squares'} held too few to show ·{' '}
        {d.recordsWithoutCoordinates.toLocaleString()}{' '}
        {d.recordsWithoutCoordinates === 1 ? 'record has' : 'records have'} no place on the map · as of{' '}
        {settings ? formatInstant(utcInstant(d.asOfUtc), settings.timeZoneId, settings.timeDisplayFormat) : '…'}
      </p>
      <div className={styles.listCard}>
        <DataTable
          label="Hot-spot squares, most records first"
          columns={columns}
          rows={cells.slice((page - 1) * size, page * size)}
          rowKey={(c) => `${c.south},${c.west}`}
          empty="No square holds enough records to show."
        />
        {cells.length > 0 && (
          <Pager
            label="Hot-spot squares pages"
            page={page}
            pageSize={size}
            totalCount={cells.length}
            onPageChange={(p) => void navigate({ search: (prev: AnalyticsSearch) => ({ ...prev, page: p }) })}
            onPageSizeChange={(n) =>
              void navigate({ search: (prev: AnalyticsSearch) => ({ ...prev, size: n, page: undefined }) })
            }
          />
        )}
      </div>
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
