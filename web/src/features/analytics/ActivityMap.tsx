/// <reference types="google.maps" />
// The analytics page's activity map (D21): a point for each record the reader may open, clustered at agency zoom, on
// Google's map with the jurisdiction's key. It is a view of the list beside it, which holds every point and is the way
// a keyboard or screen reader reads them; the map adds where. It loads only when opened ("Show map"), since every load
// sends the points' coordinates to Google, as the location's map does. A cluster zooms in when chosen; a record, or
// several at one place, is handed to the page, which lists them with their links beside the map.
import { useEffect, useRef, useState } from 'react';
import { MapPin } from 'lucide-react';
import { Button } from '../../components/Button';
import { StatusMessage } from '../../components/StatusMessage';
import { loadGoogleMaps, MapsKeyChangedError, onMapsAuthFailure } from '../../maps/loadGoogleMaps';
import type { AnalyticsMapMarker } from './api';
import { bounds, clusterPoints } from './cluster';
import { markerTitle, typeLetter } from './mapLabels';
import styles from './analytics.module.css';

export interface ActivityMapProps {
  apiKey: string;
  start: { lat: number; lng: number };
  markers: AnalyticsMapMarker[];
  /** "Map of 21 records, last 7 days". */
  label: string;
  /** The records at a marker the user chose (one, or several at one place): the page lists them with their links. */
  onSelect: (points: AnalyticsMapMarker[]) => void;
}

export function ActivityMap(props: ActivityMapProps) {
  const [open, setOpen] = useState(false);
  if (!open)
    return (
      <Button onPress={() => setOpen(true)}>
        <MapPin aria-hidden="true" />
        Show map
      </Button>
    );
  return <LoadedMap {...props} onClose={() => setOpen(false)} />;
}

function LoadedMap({ apiKey, start, markers, label, onSelect, onClose }: ActivityMapProps & { onClose: () => void }) {
  const canvas = useRef<HTMLDivElement>(null);
  const map = useRef<google.maps.Map | undefined>(undefined);
  const maps = useRef<typeof google.maps | undefined>(undefined);
  const drawn = useRef<google.maps.Marker[]>([]);
  const [failure, setFailure] = useState<string>();
  const [ready, setReady] = useState(0);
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
        const box = bounds(latest.current.markers);
        if (box) map.current.fitBounds(box, 48);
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
      map.current = undefined;
    };
  }, [apiKey, startLat, startLng]);

  // Draw the clusters for the current zoom and points.
  useEffect(() => {
    const g = maps.current;
    const m = map.current;
    if (!g || !m) return;
    for (const d of drawn.current) d.setMap(null);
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
  }, [markers, ready]);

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
        Hide map
      </Button>
    </div>
  );
}
