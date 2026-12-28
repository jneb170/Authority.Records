// The location form: what can be checked without the server, and how its values become the API's LocationRequest.
// The server stays the authority; each rule names what it mirrors. The form is built from sections (sections/*.ts); a rule that
// spans them, such as what each kind of location needs (roadmap 1.12, D2), is here.
import { z } from 'zod';
import type { FindLocationMatchesRequest, Location, LocationRequest, UpdateLocationRequest } from './api';
import { citySection } from './sections/city';
import { crossStreetSection } from './sections/crossStreet';
import { kindSection, locationKind, type LocationKind } from './sections/kind';
import { nameLines, placeSection } from './sections/place';
import { pointProblems, pointSection, pointText, typedPoint } from './sections/point';
import { premisesSection } from './sections/premises';
import { streetSection } from './sections/street';

/** The sections in screen order. */
export const locationSections = [
  kindSection,
  streetSection,
  crossStreetSection,
  citySection,
  pointSection,
  placeSection,
  premisesSection,
] as const;

const fieldsSchema = z.object({
  ...kindSection.shape,
  ...streetSection.shape,
  ...crossStreetSection.shape,
  ...citySection.shape,
  ...pointSection.shape,
  ...placeSection.shape,
  ...premisesSection.shape,
});

export type LocationFormValues = z.infer<typeof fieldsSchema>;
export type LocationField = keyof LocationFormValues;

const streetFields = [
  'streetNumber',
  'preDirectionId',
  'streetAddress',
  'streetTypeId',
  'postDirectionId',
] as const satisfies readonly LocationField[];
const unitFields = ['unitType', 'aptSuite'] as const satisfies readonly LocationField[];
const crossStreetFields = [
  'crossPreDirectionId',
  'crossStreetName',
  'crossStreetTypeId',
  'crossPostDirectionId',
] as const satisfies readonly LocationField[];

/**
 * The fields a kind does not have (LocationRules.Check refuses them, and writes an intersection's one-line address itself). The form does
 * not show them and a save sends them blank; what was typed in them stays in the form, so a kind chosen by mistake loses nothing.
 */
const fieldsWithout: Record<LocationKind, readonly LocationField[]> = {
  Address: crossStreetFields,
  Intersection: ['streetNumber', ...unitFields, 'address'],
  NamedPlace: crossStreetFields,
  DescribedPlace: crossStreetFields,
  CoordinatesOnly: [...streetFields, ...unitFields, ...crossStreetFields],
};

export const kindHas = (kind: LocationKind, field: LocationField) => !fieldsWithout[kind].includes(field);

/**
 * Whether the one-line address is that of a street the kind chosen now does not have: it goes with the street. Not one with a part
 * that this reader is not shown: the server refuses to have it taken away, so it stays, where the reader sees it.
 */
export const addressGoes = (values: LocationFormValues) =>
  values.kind === 'CoordinatesOnly' &&
  Boolean(values.address.trim()) &&
  !values.address.includes('[Withheld]') &&
  streetFields.some((f) => values[f].trim());

/** The labels of what is filled in and will not be kept with this kind, for the form to say so before the save. */
export const notKept = (values: LocationFormValues) => [
  // An intersection's one-line address is written again from its streets, so nothing is lost.
  ...fieldsWithout[values.kind].filter((f) => f !== 'address' && values[f].trim()).map((f) => locationLabels[f]),
  ...(addressGoes(values) ? [locationLabels.address] : []),
];

/**
 * Whether a named place may be saved without a name: only one that came without any, whose names name a protected person whom this reader
 * is not shown (`PlaceWords.Save.ShowsNoName`). The server keeps them, so the form does not ask.
 */
export const needsNoName = (location: Location | undefined) =>
  location?.kind === 'NamedPlace' && namesOf(location).length === 0;

/** What each kind needs, as LocationRules.Check; the ZIP, county or point an agency also asks for is the server's to say (LocationRequiredFields). */
export const locationFormSchemaFor = ({ needsNoName }: { needsNoName: boolean }) =>
  fieldsSchema.superRefine((values, context) => {
    const refuse = (field: LocationField, message: string) =>
      context.addIssue({ code: 'custom', path: [field], message });
    const has = (field: LocationField) => Boolean(values[field].trim());
    const problems = pointProblems(values);
    for (const p of problems) refuse(p.field, p.message);
    const hasPoint = has('latitude') || has('longitude');

    switch (values.kind) {
      case 'Address':
        if (!has('streetAddress')) refuse('streetAddress', 'Enter the street name.');
        if (!has('city')) refuse('city', 'Enter the city.');
        break;
      case 'Intersection':
        if (!has('streetAddress')) refuse('streetAddress', 'Enter the first street.');
        if (!has('crossStreetName')) refuse('crossStreetName', 'Enter the cross street.');
        if (!has('city')) refuse('city', 'Enter the city.');
        break;
      case 'NamedPlace':
      case 'DescribedPlace':
        if (values.kind === 'NamedPlace' && !needsNoName && namesTyped(values).length === 0)
          refuse('commonPlaceName', "Enter the place's name.");
        if (values.kind === 'DescribedPlace' && !has('placeDescription'))
          refuse('placeDescription', 'Describe the place.');
        if (!has('city') && !hasPoint) refuse('city', 'Enter the city, or the latitude and longitude.');
        if (!has('streetAddress') && streetFields.some(has))
          refuse('streetAddress', "Enter the street's name, or clear its number, directions and type.");
        break;
      case 'CoordinatesOnly':
        if (!hasPoint) refuse('latitude', 'Enter the latitude and longitude.');
        break;
    }
  });

/** Every field's label, for the error summary. */
export const locationLabels = Object.assign({}, ...locationSections.map((s) => s.labels)) as Record<
  LocationField,
  string
>;

/** The validators' property names, lower-cased (`StreetAddress` → `streetaddress`) → the form's fields. */
export const locationServerFields = Object.assign({}, ...locationSections.map((s) => s.serverFields)) as Record<
  string,
  LocationField
>;

/** Every name of the place that this reader is shown, the common place name first. */
export const namesOf = (location: Pick<Location, 'placeNames' | 'commonPlaceName'>): string[] =>
  location.placeNames?.length ? location.placeNames : location.commonPlaceName ? [location.commonPlaceName] : [];

const namesTyped = (values: Pick<LocationFormValues, 'commonPlaceName' | 'otherNames'>) =>
  [values.commonPlaceName.trim(), ...nameLines(values.otherNames)].filter(Boolean);

/** The recorded coordinate text that nobody could read as a point (roadmap 1.12, D11), or undefined. */
export const unreadCoordinates = (location: Location | undefined) =>
  location && location.latitude == null && location.coordinates?.trim() ? location.coordinates : undefined;

/** The form's values for a stored location (or a blank form). Picklist ids are strings; '' is "not set". */
export function locationValues(location?: Location): LocationFormValues {
  const names = location ? namesOf(location) : [];
  return {
    kind: locationKind(location?.kind),
    streetNumber: location?.streetNumber ?? '',
    preDirectionId: location?.preDirectionId ?? '',
    streetAddress: location?.streetAddress ?? '',
    streetTypeId: location?.streetTypeId ?? '',
    postDirectionId: location?.postDirectionId ?? '',
    unitType: location?.unitType ?? '',
    aptSuite: location?.aptSuite ?? '',
    crossPreDirectionId: location?.crossPreDirectionId ?? '',
    crossStreetName: location?.crossStreetName ?? '',
    crossStreetTypeId: location?.crossStreetTypeId ?? '',
    crossPostDirectionId: location?.crossPostDirectionId ?? '',
    city: location?.city ?? '',
    stateId: location?.stateId ?? '',
    zip: location?.zip ?? '',
    county: location?.county ?? '',
    countryId: location?.countryId ?? '',
    latitude: location?.latitude == null ? '' : String(location.latitude),
    longitude: location?.longitude == null ? '' : String(location.longitude),
    pointFrom: '',
    pointSource: '',
    pointQuality: '',
    dismissCoordinates: '',
    commonPlaceName: names[0] ?? '',
    otherNames: names.slice(1).join('\n'),
    placeDescription: location?.placeDescription ?? '',
    premiseTypeCode: location?.premiseTypeCode ?? '',
    floors: location?.floors == null ? '' : String(location.floors),
    address: location?.address ?? '',
    comments: location?.comments ?? '',
  };
}

type PointBody = Pick<
  Required<LocationRequest>,
  'latitude' | 'longitude' | 'coordinateSource' | 'coordinateAccuracyMeters' | 'geocodeQuality'
>;

/** The point, with where it came from: as it was read while the numbers are the recorded ones, else the map's word or `Typed`. */
function pointBody(
  values: LocationFormValues,
  latest: Location | undefined,
  changed: (field: LocationField) => boolean,
): PointBody {
  const stored = {
    latitude: latest?.latitude ?? null,
    longitude: latest?.longitude ?? null,
    coordinateSource: latest?.coordinateSource ?? null,
    coordinateAccuracyMeters: latest?.coordinateAccuracyMeters ?? null,
    geocodeQuality: latest?.geocodeQuality ?? null,
  };
  if (latest && !changed('latitude') && !changed('longitude')) return stored;
  const point = typedPoint(values);
  if (!point)
    return {
      latitude: null,
      longitude: null,
      coordinateSource: null,
      coordinateAccuracyMeters: null,
      geocodeQuality: null,
    };
  const text = pointText(point);
  if (
    stored.latitude !== null &&
    stored.longitude !== null &&
    text === pointText({ lat: stored.latitude, lng: stored.longitude })
  )
    return stored;
  const picked = values.pointFrom === text;
  return {
    latitude: point.lat,
    longitude: point.lng,
    coordinateSource: picked ? values.pointSource : 'Typed',
    coordinateAccuracyMeters: null,
    geocodeQuality: picked && values.pointQuality ? values.pointQuality : null,
  };
}

/** Left out on purpose: the names go as `placeNames`, the point as numbers, and the check for a duplicate is the screen's to add. */
type NotFromTheForm = 'commonPlaceName' | 'coordinates' | 'checkMatches' | 'confirmedDifferentFrom';
type LocationBody = Required<Omit<LocationRequest, NotFromTheForm>>;
type UpdateLocationBody = Required<Omit<UpdateLocationRequest, NotFromTheForm>>;

/**
 * The POST or PUT body. With `kind` a save replaces the whole location (one field left out is cleared), so the body names every
 * field the contract has: `satisfies` makes a field the contract gains a type error here until it is handled.
 *
 * `changed` says which fields the user edited (React Hook Form's dirty fields). Every other field goes back exactly as
 * `latest` (the newest read of the record) has it, so a field someone else changed while this user's lock had lapsed
 * is kept, not reverted to what this screen loaded earlier. An edited field is sent as typed (never trimmed here), blank
 * as null, and so is a field the kind does not have. A new location (no `latest`) is built from the values alone.
 */
export function toLocationRequest(
  values: LocationFormValues,
  latest?: Location,
  changed: (field: LocationField) => boolean = () => true,
): LocationBody {
  const kind = latest && !changed('kind') ? locationKind(latest.kind) : values.kind;
  const field = (key: LocationField, stored: string | null | undefined) =>
    !kindHas(kind, key) ? null : latest && !changed(key) ? (stored ?? null) : values[key].trim() ? values[key] : null;
  const stored = latest ? namesOf(latest) : [];
  const first = latest && !changed('commonPlaceName') ? stored.slice(0, 1) : [values.commonPlaceName.trim()];
  const others = latest && !changed('otherNames') ? stored.slice(1) : nameLines(values.otherNames);
  return {
    kind,
    streetNumber: field('streetNumber', latest?.streetNumber),
    preDirectionId: field('preDirectionId', latest?.preDirectionId),
    // The street's and the city's columns are never null: a kind without one sends it empty.
    streetAddress: field('streetAddress', latest?.streetAddress) ?? '',
    streetTypeId: field('streetTypeId', latest?.streetTypeId),
    postDirectionId: field('postDirectionId', latest?.postDirectionId),
    unitType: field('unitType', latest?.unitType),
    aptSuite: field('aptSuite', latest?.aptSuite),
    crossPreDirectionId: field('crossPreDirectionId', latest?.crossPreDirectionId),
    crossStreetName: field('crossStreetName', latest?.crossStreetName),
    crossStreetTypeId: field('crossStreetTypeId', latest?.crossStreetTypeId),
    crossPostDirectionId: field('crossPostDirectionId', latest?.crossPostDirectionId),
    city: field('city', latest?.city) ?? '',
    stateId: field('stateId', latest?.stateId),
    zip: field('zip', latest?.zip),
    county: field('county', latest?.county),
    countryId: field('countryId', latest?.countryId),
    ...pointBody(values, latest, changed),
    placeNames: [...first, ...others].filter(Boolean),
    placeDescription: field('placeDescription', latest?.placeDescription),
    premiseTypeCode: field('premiseTypeCode', latest?.premiseTypeCode),
    floors:
      latest && !changed('floors') ? (latest.floors ?? null) : values.floors.trim() ? Number(values.floors) : null,
    address: addressGoes(values) ? null : field('address', latest?.address),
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
  changed: (field: LocationField) => boolean,
  expectedVersion: string | null,
): UpdateLocationBody {
  return {
    ...toLocationRequest(values, latest, changed),
    dismissUnreadCoordinates: values.dismissCoordinates === 'yes',
    expectedVersion,
  } satisfies UpdateLocationBody;
}

/**
 * What to ask the index for while the form is filled in (POST /locations/matches), or undefined while there is too little to match:
 * a street or two streets with a city or ZIP code, a place's name with a city, or a point.
 */
export function matchRequest(values: LocationFormValues, excludeId?: string): FindLocationMatchesRequest | undefined {
  const body = toLocationRequest(values);
  const area = Boolean(body.city?.trim() || body.zip);
  const point = body.latitude !== null;
  const enough =
    body.kind === 'Address'
      ? Boolean(body.streetAddress) && area
      : body.kind === 'Intersection'
        ? Boolean(body.streetAddress && body.crossStreetName) && area
        : body.kind === 'NamedPlace'
          ? body.placeNames !== null && body.placeNames.length > 0 && (area || point)
          : point;
  if (!enough) return undefined;
  return {
    kind: body.kind,
    streetNumber: body.streetNumber,
    preDirectionId: body.preDirectionId,
    streetAddress: body.streetAddress || null,
    streetTypeId: body.streetTypeId,
    postDirectionId: body.postDirectionId,
    crossPreDirectionId: body.crossPreDirectionId,
    crossStreetName: body.crossStreetName,
    crossStreetTypeId: body.crossStreetTypeId,
    crossPostDirectionId: body.crossPostDirectionId,
    unitType: body.unitType,
    aptSuite: body.aptSuite,
    city: body.city || null,
    stateId: body.stateId,
    zip: body.zip,
    placeNames: body.placeNames,
    latitude: body.latitude,
    longitude: body.longitude,
    excludeLocationId: excludeId ?? null,
  };
}
