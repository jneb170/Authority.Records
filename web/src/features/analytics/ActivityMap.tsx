/// <reference types="google.maps" />
// The analytics page's activity map (D21): a point for each record the reader may open, clustered at agency zoom, on
// Google's map with the jurisdiction's key, over the agency's own boundaries where it has them. It opens with the page
// (owner, 27 December 2026: the page's map is what a reader comes for), so each opening of the page with a key is one
// map load; no other screen's map opens by itself. It is a view of the list beside it, which holds every point and is
// the way a keyboard or screen reader reads them; the map adds where. A cluster zooms in when chosen; a record, several
// at one place, or a hot-spot square is handed to the page, which lists the records with their links under the map.
import { useEffect, useRef, useState } from 'react';
import { MapPin } from 'lucide-react';
import { Button } from '../../components/Button';
import { StatusMessage } from '../../components/StatusMessage';
import { loadGoogleMaps, MapsKeyChangedError, onMapsAuthFailure } from '../../maps/loadGoogleMaps';
import type { Area } from '../geofile/api';
import { mostLabels } from '../geofile/BoundaryDrawing';
import { boxOf, labelPoint } from '../geofile/drawing';
import type { AnalyticsMapMarker, HotSpotCell } from './api';
import { bounds, clusterPoints } from './cluster';
import { cellBox, cellKey, squareName } from './hotSpots';
import { markerTitle, typeLetter } from './mapLabels';
import styles from './analytics.module.css';

export interface ActivityMapProps {
  apiKey: string;
  start: { lat: number; lng: number };
  markers: readonly AnalyticsMapMarker[];
  /** "Map of 21 records, last 7 days". */
  label: string;
  /** The map fits its points again when this changes (the window), not when a layer is hidden or shown. */
  fitKey: string;
  /** The records at a marker the user chose (one, or several at one place): the page lists them with their links. */
  onSelect: (points: AnalyticsMapMarker[]) => void;
  /**
   * The hot-spot layer (roadmap 2.8): when given, the map draws these squares, shaded by their count with the count
   * written in each, in place of the points. The page lists the same squares, so the map is never the only way to them.
   */
  heat?: readonly HotSpotCell[] | undefined;
  /** The square whose records the page lists, drawn with a heavier line. */
  chosenCell?: HotSpotCell | undefined;
  onSelectCell?: (cell: HotSpotCell) => void;
  /** The agency's boundaries (its beats, where it has them), drawn as lines under the records. */
  areas?: readonly Area[] | undefined;
  /**
   * Where the page has a drawing of its own to show instead: closing the map goes to it (`onClosed`) rather than to
   * "Show map", and a map that cannot load hands over to it with the reason (`onFailed`).
   */
  instead?: { onClosed: () => void; onFailed: (reason: string) => void; closeLabel: string } | undefined;
}

export function ActivityMap(props: ActivityMapProps) {
  const { instead } = props;
  const [open, setOpen] = useState(true);
  if (!open)
    return (
      <Button onPress={() => setOpen(true)}>
        <MapPin aria-hidden="true" />
        Show map
      </Button>
    );
  return (
    <LoadedMap
      {...props}
      closeLabel={instead?.closeLabel ?? 'Hide map'}
      onClose={() => (instead ? instead.onClosed() : setOpen(false))}
    />
  );
}

/** Google's map is light in both themes, so what is drawn on it is dark in both: no token of the theme fits. */
const labelColor = '#1f2937';
/** Told apart from the yellow of the map's own main roads. */
const heatColor = '#b45309';

function LoadedMap({
  apiKey,
  start,
  markers,
  label,
  fitKey,
  onSelect,
  onClose,
  closeLabel,
  heat,
  chosenCell,
  onSelectCell,
  areas,
  instead,
}: ActivityMapProps & { onClose: () => void; closeLabel: string }) {
  const canvas = useRef<HTMLDivElement>(null);
  const map = useRef<google.maps.Map | undefined>(undefined);
  const maps = useRef<typeof google.maps | undefined>(undefined);
  const drawn = useRef<{ setMap: (map: null) => void }[]>([]);
  const lines = useRef<{ setMap: (map: null) => void }[]>([]);
  const [failure, setFailure] = useState<string>();
  const [ready, setReady] = useState(0);
  // The window the map was last fitted to, so a new window's points are brought into view.
  const fitted = useRef<string | undefined>(undefined);
  const { lat: startLat, lng: startLng } = start;
  // The latest handlers, for the listeners registered when the map loaded.
  const latest = useRef({ onSelect, onSelectCell, onFailed: instead?.onFailed });
  useEffect(() => {
    latest.current = { onSelect, onSelectCell, onFailed: instead?.onFailed };
  });

  // Load the map once.
  useEffect(() => {
    let cancelled = false;
    const fail = (reason: string) => {
      if (cancelled) return;
      if (latest.current.onFailed) latest.current.onFailed(reason);
      else setFailure(reason);
    };
    const stopAuth = onMapsAuthFailure(() => fail("Google refused this jurisdiction's Maps key."));
    void loadGoogleMaps(apiKey)
      .then((g) => {
        if (cancelled || !canvas.current) return;
        maps.current = g;
        map.current = new g.Map(canvas.current, {
          center: { lat: startLat, lng: startLng },
          zoom: 12,
          mapTypeControl: false,
          streetViewControl: false,
          clickableIcons: false,
          // One finger scrolls the page over the map, two move it (roadmap 1.23, D19).
          gestureHandling: 'cooperative',
        });
        map.current.addListener('idle', () => setReady((n) => n + 1));
      })
      .catch((e: unknown) => {
        fail(
          e instanceof MapsKeyChangedError
            ? 'Reload the page to see the map: it was loaded here with another key.'
            : 'The map could not be loaded. The list below holds every record.',
        );
      });
    return () => {
      cancelled = true;
      stopAuth();
      for (const m of drawn.current) m.setMap(null);
      drawn.current = [];
      for (const l of lines.current) l.setMap(null);
      lines.current = [];
      map.current = undefined;
      fitted.current = undefined;
    };
  }, [apiKey, startLat, startLng]);

  // The boundaries: their lines and codes, under whatever the map shows, and never in the way of a press.
  const loaded = ready > 0;
  useEffect(() => {
    const g = maps.current;
    const m = map.current;
    if (!g || !m || !loaded) return;
    for (const l of lines.current) l.setMap(null);
    lines.current = (areas ?? []).flatMap((area) => {
      const drawnArea: { setMap: (map: null) => void }[] = [
        new g.Polygon({
          map: m,
          paths: (area.geometry?.coordinates ?? []).flatMap((polygon) =>
            polygon.map((ring) => ring.map(([lng = 0, lat = 0]) => ({ lat, lng }))),
          ),
          strokeColor: labelColor,
          strokeOpacity: 0.7,
          strokeWeight: 2,
          fillOpacity: 0,
          clickable: false,
          zIndex: 1,
        }),
      ];
      const position = (areas?.length ?? 0) <= mostLabels ? labelPoint(area) : undefined;
      if (position)
        drawnArea.push(
          new g.Marker({
            map: m,
            position,
            clickable: false,
            icon: { path: g.SymbolPath.CIRCLE, scale: 0 },
            label: { text: area.code, color: labelColor, fontWeight: '700', fontSize: '15px' },
            zIndex: 1,
          }),
        );
      return drawnArea;
    });
  }, [areas, loaded]);

  // Draw the clusters for the current zoom and points, or the squares.
  useEffect(() => {
    const g = maps.current;
    const m = map.current;
    if (!g || !m) return;
    if (fitted.current !== fitKey) {
      // Fitting moves the map, whose next idle draws the points again at the new zoom.
      fitted.current = fitKey;
      const box = boxOf([...(areas ?? []).map((area) => area.box), heat ? boxOf(heat.map(cellBox)) : bounds(markers)]);
      if (box) m.fitBounds(box, 48);
    }
    for (const d of drawn.current) d.setMap(null);
    drawn.current = [];
    if (heat) {
      // One hue, darker for more against the largest shown, with the count written in the square.
      const most = Math.max(1, ...heat.map((c) => c.count));
      drawn.current = heat.flatMap((c) => {
        const chosen = chosenCell !== undefined && cellKey(chosenCell) === cellKey(c);
        const square = new g.Rectangle({
          map: m,
          bounds: cellBox(c),
          fillColor: heatColor,
          fillOpacity: 0.25 + 0.5 * (c.count / most),
          strokeColor: chosen ? labelColor : heatColor,
          strokeOpacity: 1,
          strokeWeight: chosen ? 4 : 2,
          zIndex: chosen ? 3 : 2,
        });
        const figure = new g.Marker({
          map: m,
          position: { lat: (c.south + c.north) / 2, lng: (c.west + c.east) / 2 },
          title: squareName(c),
          icon: { path: g.SymbolPath.CIRCLE, scale: 12, fillColor: '#ffffff', fillOpacity: 0.9, strokeWeight: 0 },
          label: { text: c.count.toLocaleString(), color: labelColor, fontWeight: '700', fontSize: '14px' },
          zIndex: 4,
        });
        for (const target of [square, figure]) target.addListener('click', () => latest.current.onSelectCell?.(c));
        return [square, figure];
      });
      return;
    }
    drawn.current = clusterPoints(markers, m.getZoom() ?? 12).map((c) => {
      const single = c.points.length === 1 ? c.points[0] : undefined;
      const marker = new g.Marker({
        map: m,
        position: { lat: c.lat, lng: c.lng },
        title: single ? markerTitle(single) : `${c.points.length} records`,
        label: single ? typeLetter(single.recordType) : String(c.points.length),
      });
      marker.addListener('click', () => {
        const zoom = m.getZoom() ?? 12;
        const first = c.points[0];
        const sameSpot = !!first && c.points.every((p) => p.lat === first.lat && p.lng === first.lng);
        if (c.points.length > 1 && !sameSpot && zoom < 17) {
          const box = bounds(c.points);
          if (box) m.fitBounds(box, 48);
          return;
        }
        latest.current.onSelect(c.points);
      });
      return marker;
    });
  }, [markers, ready, fitKey, heat, chosenCell, areas]);

  return (
    <div className={styles.mapBlock}>
      {failure ? (
        <StatusMessage kind="warning" title="The map is not available">
          {failure}
        </StatusMessage>
      ) : (
        <>
          <div ref={canvas} className={styles.mapCanvas} role="region" aria-label={label} />
          {!heat && (
            <p className={styles.note}>
              A letter is one record (I incident, A arrest, C citation); a number is that many records near each other.
              Press a number to zoom in, and a letter to list its record under the map.
            </p>
          )}
        </>
      )}
      <Button variant="quiet" onPress={onClose}>
        {closeLabel}
      </Button>
    </div>
  );
}
