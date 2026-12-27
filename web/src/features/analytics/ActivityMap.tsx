/// <reference types="google.maps" />
// The analytics page's activity map (D21): a point for each record the reader may open, clustered at agency zoom, on
// Google's map with the jurisdiction's key. It is a view of the list beside it, which holds every point and is the way
// a keyboard or screen reader reads them; the map adds where. It loads only when opened ("Show map", or "Show on the
// street map" where the page draws the agency's own boundaries first), since every load sends the points' coordinates
// to Google, as the location's map does. A cluster zooms in when chosen; a record, or
// several at one place, is handed to the page, which lists them with their links beside the map.
import { useEffect, useRef, useState } from 'react';
import { MapPin } from 'lucide-react';
import { Button } from '../../components/Button';
import { StatusMessage } from '../../components/StatusMessage';
import { loadGoogleMaps, MapsKeyChangedError, onMapsAuthFailure } from '../../maps/loadGoogleMaps';
import type { AnalyticsMapMarker, HotSpotCell } from './api';
import { bounds, clusterPoints } from './cluster';
import { markerTitle, typeLetter } from './mapLabels';
import styles from './analytics.module.css';

export interface ActivityMapProps {
  apiKey: string;
  start: { lat: number; lng: number };
  markers: AnalyticsMapMarker[];
  /** "Map of 21 records, last 7 days". */
  label: string;
  /** The map fits its points again when this changes (the window), not when a layer is hidden or shown. */
  fitKey: string;
  /** The records at a marker the user chose (one, or several at one place): the page lists them with their links. */
  onSelect: (points: AnalyticsMapMarker[]) => void;
  /**
   * The hot-spot layer (roadmap 2.8): when given, the map draws these squares, shaded by their count, in place of the
   * points. The page lists the same squares with their counts, so the shading is never the only way to read one.
   */
  heat?: HotSpotCell[];
  /**
   * Where the page has shown its own drawing first and the user has asked for the street map: the map loads at once,
   * and closing it goes back to the drawing (`onClosed`) rather than to "Show map".
   */
  opened?: { onClosed: () => void; closeLabel: string };
}

export function ActivityMap(props: ActivityMapProps) {
  const { opened } = props;
  const [open, setOpen] = useState(opened !== undefined);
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
      closeLabel={opened?.closeLabel ?? 'Hide map'}
      onClose={() => (opened ? opened.onClosed() : setOpen(false))}
    />
  );
}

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
}: ActivityMapProps & { onClose: () => void; closeLabel: string }) {
  const canvas = useRef<HTMLDivElement>(null);
  const map = useRef<google.maps.Map | undefined>(undefined);
  const maps = useRef<typeof google.maps | undefined>(undefined);
  const drawn = useRef<google.maps.Marker[]>([]);
  const squares = useRef<google.maps.Rectangle[]>([]);
  const [failure, setFailure] = useState<string>();
  const [ready, setReady] = useState(0);
  // The window the map was last fitted to, so a new window's points are brought into view.
  const fitted = useRef<string | undefined>(undefined);
  const { lat: startLat, lng: startLng } = start;
  // The latest points and choice handler, for the listeners registered when the map loaded.
  const latest = useRef({ markers, onSelect });
  useEffect(() => {
    latest.current = { markers, onSelect };
  });

  // Load the map once.
  useEffect(() => {
    let cancelled = false;
    const stopAuth = onMapsAuthFailure(() => !cancelled && setFailure("Google refused this jurisdiction's Maps key."));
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
        });
        map.current.addListener('idle', () => setReady((n) => n + 1));
      })
      .catch((e: unknown) => {
        if (cancelled) return;
        setFailure(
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
      for (const r of squares.current) r.setMap(null);
      squares.current = [];
      map.current = undefined;
      fitted.current = undefined;
    };
  }, [apiKey, startLat, startLng]);

  // Draw the clusters for the current zoom and points.
  useEffect(() => {
    const g = maps.current;
    const m = map.current;
    if (!g || !m) return;
    if (fitted.current !== fitKey) {
      // Fitting moves the map, whose next idle draws the points again at the new zoom.
      fitted.current = fitKey;
      const box = heat
        ? bounds(
            heat.flatMap((c) => [
              { lat: c.south, lng: c.west },
              { lat: c.north, lng: c.east },
            ]),
          )
        : bounds(markers);
      if (box) m.fitBounds(box, 48);
    }
    for (const d of drawn.current) d.setMap(null);
    drawn.current = [];
    for (const r of squares.current) r.setMap(null);
    squares.current = [];
    if (heat) {
      // One hue, shaded by the square's count against the largest shown. The counts are in the list beside the map.
      const fill = getComputedStyle(document.documentElement).getPropertyValue('--color-accent').trim() || '#f0a91c';
      const most = Math.max(1, ...heat.map((c) => c.count));
      squares.current = heat.map(
        (c) =>
          new g.Rectangle({
            map: m,
            bounds: { north: c.north, south: c.south, east: c.east, west: c.west },
            fillColor: fill,
            fillOpacity: 0.15 + 0.6 * (c.count / most),
            strokeColor: fill,
            strokeOpacity: 0.9,
            strokeWeight: 1,
            clickable: false,
          }),
      );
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
  }, [markers, ready, fitKey, heat]);

  return (
    <div className={styles.mapBlock}>
      {failure ? (
        <StatusMessage kind="warning" title="The map is not available">
          {failure}
        </StatusMessage>
      ) : (
        <div ref={canvas} className={styles.mapCanvas} role="region" aria-label={label} />
      )}
      <Button variant="quiet" onPress={onClose}>
        {closeLabel}
      </Button>
    </div>
  );
}
