/// <reference types="google.maps" />
// The location's map section (Documents/specs/web-locations.md, "The map"): a convenience over the typed fields, never
// the only way to read or enter an address. Shown only when the jurisdiction has a Google Maps key.
//  - Reading: "Show map" loads a map of the coordinates on request, since every load sends them to Google.
//  - Editing: "Pick from map" opens a map at the record's coordinates, else the agency's start point. A search for
//    an address (our own labelled field, geocoded by Google), a click on the map, or a dragged marker fills the form
//    through `onPlace`; coordinates typed into the form move the marker.
import { useEffect, useId, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { MapPin, Search, X } from 'lucide-react';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import { StatusMessage } from '../../../components/StatusMessage';
import { mapSettingsQuery } from '../api';
import type { Point } from '../sections/point';
import { loadGoogleMaps, MapsKeyChangedError, onMapsAuthFailure } from '../../../maps/loadGoogleMaps';
import type { PickedPlace, PlaceComponent } from './placeFields';
import styles from '../locations.module.css';

export interface LocationMapProps {
  formId: string;
  isReadOnly: boolean;
  /** The form's current point. */
  point: Point | undefined;
  /** Whether a pick fills the street and address too: the kinds that are found by them. Else only the point and the area around it. */
  fillsAddress: boolean;
  /** What the map shows, for its label ("Map of 909 E 14th St"). */
  title: string;
  /** A place picked on the map, for the form to fill from. */
  onPlace?: (place: PickedPlace) => void;
}

/** The section, or nothing when the jurisdiction has no key (as the Blazor page hides its map card). */
export function LocationMapSection(props: LocationMapProps) {
  const { data: settings } = useQuery(mapSettingsQuery);
  const { point } = props;
  if (!settings?.mapsApiKey) return null;
  // Reading a record without coordinates there is nothing to map.
  if (props.isReadOnly && !point) return null;
  const titleId = `${props.formId}-sec-map`;
  return (
    <section className={styles.card} aria-labelledby={titleId}>
      <h2 id={titleId} tabIndex={-1} className={styles.cardTitle}>
        Map
      </h2>
      {/* Keyed on the mode, so switching between reading and editing starts with the map closed. */}
      <LocationMap
        key={props.isReadOnly ? 'read' : 'edit'}
        {...props}
        apiKey={settings.mapsApiKey}
        start={{ lat: settings.startLatitude, lng: settings.startLongitude }}
      />
    </section>
  );
}

/** How long typing in the coordinates field pauses before the marker moves (ms). */
const typedCoordinatesPause = 500;

/** Google's word for how close its match is (LocationType), as GeocodeQualities. */
const qualities: Record<string, string> = {
  ROOFTOP: 'Rooftop',
  RANGE_INTERPOLATED: 'Interpolated',
  GEOMETRIC_CENTER: 'Center',
  APPROXIMATE: 'Approximate',
};

/** An address search's answer: the point is the geocoder's. */
const fromGeocoder = (r: google.maps.GeocoderResult): PickedPlace => ({
  source: 'Geocoder',
  quality: qualities[r.geometry.location_type],
  components: r.address_components.map((c): PlaceComponent => ({
    types: c.types,
    longText: c.long_name,
    shortText: c.short_name,
  })),
  lat: r.geometry.location.lat(),
  lng: r.geometry.location.lng(),
  formattedAddress: r.formatted_address,
});

function LocationMap({
  isReadOnly,
  point,
  fillsAddress,
  title,
  onPlace,
  apiKey,
  start,
}: LocationMapProps & { apiKey: string; start: { lat: number; lng: number } }) {
  const [open, setOpen] = useState(false);
  // Why the map is not shown, when it failed; a new attempt (Try again) loads it afresh.
  // `retry` is false where loading again cannot help (a refused key, a key from another sign-in): then a reload.
  const [failure, setFailure] = useState<{ message: string; retry: boolean }>();
  const [attempt, setAttempt] = useState(0);
  const [announcement, setAnnouncement] = useState('');
  const [query, setQuery] = useState('');
  const canvas = useRef<HTMLDivElement>(null);
  const searchArea = useRef<HTMLDivElement>(null);
  const block = useRef<HTMLDivElement>(null);
  // The latest onPlace, so listeners registered when the map opened fill the form with the current picklists.
  const onPlaceRef = useRef(onPlace);
  const fillsAddressRef = useRef(fillsAddress);
  useEffect(() => {
    onPlaceRef.current = onPlace;
    fillsAddressRef.current = fillsAddress;
  });
  const map = useRef<google.maps.Map | undefined>(undefined);
  const marker = useRef<google.maps.Marker | undefined>(undefined);
  const maps = useRef<typeof google.maps | undefined>(undefined);
  // The coordinates as they are when the map arrives, which may be later than the opening that asked for it.
  const pointRef = useRef(point);
  useEffect(() => {
    pointRef.current = point;
  });
  const regionLabel = `Map of ${title}`;
  const searchId = useId();

  const reverseGeocode = async (latLng: google.maps.LatLng) => {
    const g = maps.current;
    const onPlace = onPlaceRef.current;
    if (!g || !onPlace) return;
    try {
      const { results } = await new g.Geocoder().geocode({ location: latLng });
      const best = results[0];
      // The point itself is what the user chose; the address is the nearest Google knows.
      onPlace(
        best
          ? { ...fromGeocoder(best), source: 'MapPin', quality: undefined, lat: latLng.lat(), lng: latLng.lng() }
          : { components: [], source: 'MapPin', lat: latLng.lat(), lng: latLng.lng() },
      );
      setAnnouncement(
        best && fillsAddressRef.current
          ? `Address filled from the map: ${best.formatted_address}`
          : 'Coordinates filled from the map.',
      );
    } catch {
      onPlace({ components: [], source: 'MapPin', lat: latLng.lat(), lng: latLng.lng() });
      setAnnouncement('Coordinates filled from the map; no address was found there.');
    }
  };

  // Load and draw the map when it is opened; tear it down when it is closed.
  useEffect(() => {
    if (!open) return;
    let cancelled = false;
    const stopAuth = onMapsAuthFailure(
      () =>
        !cancelled &&
        setFailure({
          message: "Google refused this jurisdiction's Maps key. The address fields work without the map.",
          retry: false,
        }),
    );
    void loadGoogleMaps(apiKey)
      .then((g) => {
        if (cancelled || !canvas.current) return;
        maps.current = g;
        const at = pointRef.current;
        map.current = new g.Map(canvas.current, {
          center: at ?? start,
          zoom: at ? 17 : 13,
          mapTypeControl: false,
          streetViewControl: false,
          clickableIcons: false,
          // One finger scrolls the page over the map, two move it (roadmap 1.23, D19).
          gestureHandling: 'cooperative',
        });
        marker.current = new g.Marker({
          map: map.current,
          position: at ?? undefined,
          draggable: !isReadOnly,
          title,
        });
        if (!isReadOnly) {
          map.current.addListener('click', (e: google.maps.MapMouseEvent) => {
            if (!e.latLng) return;
            marker.current?.setPosition(e.latLng);
            void reverseGeocode(e.latLng);
          });
          marker.current.addListener('dragend', () => {
            const at = marker.current?.getPosition();
            if (at) void reverseGeocode(at);
          });
        }
      })
      .catch((e: unknown) => {
        if (cancelled) return;
        setFailure(
          e instanceof MapsKeyChangedError
            ? { message: 'Reload the page to see the map: it was loaded here with another key.', retry: false }
            : { message: 'The map could not be loaded. The address fields work without it.', retry: true },
        );
      });
    return () => {
      cancelled = true;
      stopAuth();
      marker.current?.setMap(null);
      marker.current = undefined;
      map.current = undefined;
    };
    // The map is drawn once per opening; later coordinates move the marker (below), not a new map.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, apiKey, isReadOnly, attempt]);

  // Coordinates typed into the form move the marker once the typing pauses, so the map does not pan to (and Google
  // does not receive) each half-typed value; cleared coordinates take the marker off the map.
  useEffect(() => {
    const timer = window.setTimeout(() => {
      if (!map.current || !marker.current) return;
      if (!point) {
        marker.current.setPosition(null);
        return;
      }
      const at = marker.current.getPosition();
      // The form keeps six decimals (placeFields.ts), so a point picked on the map comes back rounded
      // by up to 5e-7: that is the same point, and the map must not pan under the user's click.
      if (at && Math.abs(at.lat() - point.lat) < 1e-6 && Math.abs(at.lng() - point.lng) < 1e-6) return;
      marker.current.setPosition(point);
      map.current.panTo(point);
    }, typedCoordinatesPause);
    return () => window.clearTimeout(timer);
  }, [point?.lat, point?.lng]); // eslint-disable-line react-hooks/exhaustive-deps

  const search = async () => {
    const g = maps.current;
    const text = query.trim();
    if (!text) return;
    if (!g) {
      setAnnouncement('The map is still loading. Try again in a moment.');
      return;
    }
    try {
      const { results } = await new g.Geocoder().geocode({
        address: text,
        bounds: map.current?.getBounds() ?? undefined,
      });
      const best = results[0];
      if (!best) {
        setAnnouncement(`No address found for ${text}.`);
        return;
      }
      marker.current?.setPosition(best.geometry.location);
      map.current?.panTo(best.geometry.location);
      map.current?.setZoom(17);
      onPlaceRef.current?.(fromGeocoder(best));
      setAnnouncement(
        `${fillsAddressRef.current ? 'Address' : 'Coordinates'} filled from the map: ${best.formatted_address}`,
      );
    } catch {
      setAnnouncement(`No address found for ${text}.`);
    }
  };
  const searchRef = useRef(search);
  useEffect(() => {
    searchRef.current = search;
  });

  // In the search area, Enter searches (and does not submit the location form). Escape in the search box is left to
  // the box (it clears it) rather than reaching the Release or Cancel shortcut, which listens on window. Elsewhere in
  // the map section (Find included) nothing uses Escape, so there it releases or cancels as anywhere on the form.
  useEffect(() => {
    const area = searchArea.current;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        e.stopPropagation();
        void searchRef.current();
      } else if (e.key === 'Escape' && e.target instanceof HTMLInputElement) {
        e.stopPropagation();
      }
    };
    area?.addEventListener('keydown', onKey);
    return () => area?.removeEventListener('keydown', onKey);
    // The search box is a new element whenever the map reappears (after a failure, or reopened): listen on that one.
  }, [open, failure]);

  // The map's own button, which takes focus back when Try again removes the message holding it.
  const focusToggle = () => block.current?.querySelector<HTMLElement>('button[aria-expanded]')?.focus();

  return (
    <div ref={block} className={styles.mapBlock}>
      <p className={styles.mapNote}>
        {isReadOnly
          ? 'Opening the map sends these coordinates to Google.'
          : `Search, click the map or drag the pin to fill the ${fillsAddress ? 'address and the coordinates' : 'coordinates'}. While the map is open, Google receives its coordinates, what you search for, the point you pick and coordinates you type.`}
      </p>
      <Button
        variant="secondary"
        aria-expanded={open}
        onPress={() => {
          // Closing or reopening starts afresh: an earlier failure does not keep the map hidden.
          setFailure(undefined);
          setOpen((o) => !o);
        }}
      >
        {open ? <X aria-hidden="true" /> : <MapPin aria-hidden="true" />}
        {open ? 'Close map' : isReadOnly ? 'Show map' : 'Pick from map'}
      </Button>
      {/* The error sits under the toggle, which keeps focus; Try again loads the map afresh. */}
      {failure && (
        <StatusMessage
          kind="error"
          actions={
            failure.retry ? (
              <Button
                variant="secondary"
                onPress={() => {
                  setFailure(undefined);
                  setOpen(true);
                  setAttempt((n) => n + 1);
                  focusToggle();
                }}
              >
                Try again
              </Button>
            ) : (
              <Button variant="secondary" onPress={() => window.location.reload()}>
                Reload the page
              </Button>
            )
          }
        >
          {failure.message}
        </StatusMessage>
      )}
      {open && !failure && (
        <>
          {!isReadOnly && (
            // Not a <form>: it sits inside the location form. Its button and Enter in its field search.
            <div ref={searchArea} role="search" aria-label="Search the map" className={styles.mapSearch}>
              <TextField id={searchId} label="Search for an address" type="search" value={query} onChange={setQuery} />
              <Button variant="secondary" onPress={() => void search()}>
                <Search aria-hidden="true" />
                Find
              </Button>
            </div>
          )}
          <div ref={canvas} className={styles.mapCanvas} role="region" aria-label={regionLabel} />
        </>
      )}
      <p role="status" aria-live="polite" className="sr-only">
        {announcement}
      </p>
    </div>
  );
}
