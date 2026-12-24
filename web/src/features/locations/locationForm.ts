// The location form: what can be checked without the server, and how its values become the API's LocationRequest.
// The server stays the authority; each rule names what it mirrors. The form is built from sections
// (sections/*.ts), so the location index upgrade (roadmap 1.12) adds a section without touching the others.
import { z } from 'zod';
import type { Location, LocationRequest, UpdateLocationRequest } from './api';
import { placeSection } from './sections/place';
import { citySection } from './sections/city';
import { streetSection } from './sections/street';

/** The sections in screen order. A new section is a new file and one line here. */
export const locationSections = [streetSection, citySection, placeSection] as const;

// A rule that spans sections (1.12: an intersection has two streets and no number) goes in a .superRefine here,
// not in a section.
export const locationFormSchema = z.object({
  ...streetSection.shape,
  ...citySection.shape,
  ...placeSection.shape,
});

export type LocationFormValues = z.infer<typeof locationFormSchema>;

/** Every field's label, for the error summary. */
export const locationLabels = Object.assign({}, ...locationSections.map((s) => s.labels)) as Record<
  keyof LocationFormValues,
  string
>;

/** The validators' property names, lower-cased (`StreetAddress` → `streetaddress`) → the form's fields. */
export const locationServerFields = Object.assign({}, ...locationSections.map((s) => s.serverFields)) as Record<
  string,
  keyof LocationFormValues
>;

/** The form's values for a stored location (or a blank form). Picklist ids are strings; '' is "not set". */
export function locationValues(location?: Location): LocationFormValues {
  return {
    streetNumber: location?.streetNumber ?? '',
    preDirectionId: location?.preDirectionId ?? '',
    streetAddress: location?.streetAddress ?? '',
    streetTypeId: location?.streetTypeId ?? '',
    postDirectionId: location?.postDirectionId ?? '',
    aptSuite: location?.aptSuite ?? '',
    city: location?.city ?? '',
    stateId: location?.stateId ?? '',
    zip: location?.zip ?? '',
    countryId: location?.countryId ?? '',
    commonPlaceName: location?.commonPlaceName ?? '',
    coordinates: location?.coordinates ?? '',
    address: location?.address ?? '',
    comments: location?.comments ?? '',
  };
}

/**
 * What roadmap 1.12 PRs 2 and 3 added to the contract. This form does not show these fields yet (PR 8), so it sends none of
 * them, `kind` least of all: a PUT that says the kind saves the location whole, and would clear every field here that
 * the form does not know. Without `kind` the server keeps them, and reads the point from `coordinates` when that changed. PR 8
 * removes this list.
 */
type FieldsNotShownYet =
  | 'kind'
  | 'crossPreDirectionId'
  | 'crossStreetName'
  | 'crossStreetTypeId'
  | 'crossPostDirectionId'
  | 'unitType'
  | 'county'
  | 'placeDescription'
  | 'placeNames'
  | 'premiseTypeCode'
  | 'floors'
  | 'latitude'
  | 'longitude'
  | 'coordinateSource'
  | 'coordinateAccuracyMeters'
  | 'geocodeQuality';

type LocationBody = Required<Omit<LocationRequest, FieldsNotShownYet>>;
type UpdateLocationBody = Required<Omit<UpdateLocationRequest, FieldsNotShownYet>>;

/**
 * The POST or PUT body. A save replaces every field of a street address (LocationRequest: one left out is cleared), so
 * the body names every field the contract has but the ones above: `satisfies` makes a field the contract gains a type
 * error here until it is handled.
 *
 * `changed` says which fields the user edited (React Hook Form's dirty fields). Every other field goes back exactly as
 * `latest` (the newest read of the record) has it, so a field someone else changed while this user's lock had lapsed
 * is kept, not reverted to what this screen loaded earlier. An edited field is sent as typed (never trimmed here), blank
 * as null. A new location (no `latest`) is built from the values alone.
 */
export function toLocationRequest(
  values: LocationFormValues,
  latest?: Location,
  changed: (field: keyof LocationFormValues) => boolean = () => true,
): LocationBody {
  const field = <K extends keyof LocationFormValues>(key: K, stored: string | null | undefined) =>
    latest && !changed(key) ? (stored ?? null) : values[key].trim() ? values[key] : null;
  return {
    streetNumber: field('streetNumber', latest?.streetNumber),
    preDirectionId: field('preDirectionId', latest?.preDirectionId),
    // Required (never null): the validators refuse a blank, so the value goes as it is.
    streetAddress: latest && !changed('streetAddress') ? latest.streetAddress : values.streetAddress,
    streetTypeId: field('streetTypeId', latest?.streetTypeId),
    postDirectionId: field('postDirectionId', latest?.postDirectionId),
    aptSuite: field('aptSuite', latest?.aptSuite),
    city: latest && !changed('city') ? latest.city : values.city,
    stateId: field('stateId', latest?.stateId),
    zip: field('zip', latest?.zip),
    countryId: field('countryId', latest?.countryId),
    commonPlaceName: field('commonPlaceName', latest?.commonPlaceName),
    coordinates: field('coordinates', latest?.coordinates),
    address: field('address', latest?.address),
    comments: field('comments', latest?.comments),
  } satisfies LocationBody;
}

/**
 * The PUT body: the fields as for a new location, and `expectedVersion`, the version of the read this edit began from
 * (the values the form was loaded with). A save over a newer version is refused with 409 `concurrency`, so someone
 * else's change is never overwritten unseen. A fresh read taken at save time would never be stale, so it is not sent.
 */
export function toUpdateLocationRequest(
  values: LocationFormValues,
  latest: Location,
  changed: (field: keyof LocationFormValues) => boolean,
  expectedVersion: string | null,
): UpdateLocationBody {
  return { ...toLocationRequest(values, latest, changed), expectedVersion } satisfies UpdateLocationBody;
}

/**
 * "32.7767, -96.797" as a latitude and longitude, or null when the text is not that. It drives the map and a hint; the server
 * decides (GeoCoordinates.TryReadPoint), and refuses new text that is no point (422 `location.coordinates-unreadable`).
 */
export function parseCoordinates(value: string | null | undefined): { lat: number; lng: number } | null {
  const match = /^\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*$/.exec(value ?? '');
  if (!match) return null;
  const lat = Number(match[1]);
  const lng = Number(match[2]);
  if (lat < -90 || lat > 90 || lng < -180 || lng > 180) return null;
  return { lat, lng };
}
