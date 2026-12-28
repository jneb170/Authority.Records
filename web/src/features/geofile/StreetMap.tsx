/// <reference types="google.maps" />
// A version's boundaries over Google's street map, with the jurisdiction's key: to see that they lie on the right streets before a draft is put in
// force. Opened by a button, as the other maps are. The shapes are drawn in the browser; Google is told which part of the world is shown.
import { useEffect, useRef, useState } from 'react';
import { StatusMessage } from '../../components/StatusMessage';
import { loadGoogleMaps, MapsKeyChangedError, onMapsAuthFailure } from '../../maps/loadGoogleMaps';
import type { Area } from './api';
import { mostLabels } from './BoundaryDrawing';
import { boxOf, labelPoint } from './drawing';
import styles from './geofile.module.css';

const token = (name: string, otherwise: string) =>
  getComputedStyle(document.documentElement).getPropertyValue(name).trim() || otherwise;

export function StreetMap({
  apiKey,
  areas,
  chosen,
  label,
}: {
  apiKey: string;
  areas: readonly Area[];
  chosen: string | undefined;
  label: string;
}) {
  const canvas = useRef<HTMLDivElement>(null);
  const [loaded, setLoaded] = useState<{ maps: typeof google.maps; map: google.maps.Map }>();
  const [failure, setFailure] = useState<string>();

  useEffect(() => {
    let cancelled = false;
    const stopAuth = onMapsAuthFailure(() => !cancelled && setFailure("Google refused this jurisdiction's Maps key."));
    loadGoogleMaps(apiKey)
      .then((maps) => {
        if (cancelled || !canvas.current) return;
        const map = new maps.Map(canvas.current, {
          mapTypeControl: false,
          streetViewControl: false,
          clickableIcons: false,
        });
        setLoaded({ maps, map });
      })
      .catch((e: unknown) => {
        if (cancelled) return;
        setFailure(
          e instanceof MapsKeyChangedError
            ? 'Reload the page to see the map: it was loaded here with another key.'
            : 'The map could not be loaded. The drawing shows the same boundaries.',
        );
      });
    return () => {
      cancelled = true;
      stopAuth();
      setLoaded(undefined);
    };
  }, [apiKey]);

  // Another version's areas are brought into view; choosing one leaves the map where the person moved it.
  useEffect(() => {
    const box = boxOf(areas.map((a) => a.box));
    if (loaded && box) loaded.map.fitBounds(box, 24);
  }, [loaded, areas]);

  useEffect(() => {
    if (!loaded) return;
    const { maps, map } = loaded;
    const color = token('--color-accent', '#f0a91c');
    const drawn: { setMap: (map: null) => void }[] = [];
    for (const area of areas) {
      const isChosen = area.code === chosen;
      drawn.push(
        new maps.Polygon({
          map,
          paths: (area.geometry?.coordinates ?? []).flatMap((polygon) =>
            polygon.map((ring) => ring.map(([lng = 0, lat = 0]) => ({ lat, lng }))),
          ),
          strokeColor: color,
          strokeWeight: isChosen ? 4 : 2,
          fillColor: color,
          fillOpacity: isChosen ? 0.45 : 0.12,
          clickable: false,
          zIndex: isChosen ? 2 : 1,
        }),
      );
      const position = areas.length <= mostLabels || isChosen ? labelPoint(area) : undefined;
      if (position)
        drawn.push(
          new maps.Marker({
            map,
            position,
            clickable: false,
            icon: { path: maps.SymbolPath.CIRCLE, scale: 0 },
            label: { text: area.code, fontWeight: '700', fontSize: '15px' },
          }),
        );
    }
    return () => drawn.forEach((d) => d.setMap(null));
  }, [loaded, areas, chosen]);

  return failure ? (
    <StatusMessage kind="warning" title="The map is not available">
      {failure}
    </StatusMessage>
  ) : (
    <div ref={canvas} className={styles.streetMap} role="region" aria-label={label} />
  );
}
