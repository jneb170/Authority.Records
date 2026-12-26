// A place picked on the map (Google's address components, a point and its formatted address) as the location form's
// values. A value Google returns replaces the field; one it does not return leaves the field as it is, except that a
// new street (a route) replaces the whole street: its number, unit, directions and type are cleared when Google
// does not give them, so the old street's parts never stick to the new one. The street splits into directions, name
// and type by parseStreet; the state and country match the agency's picklist items by their code. A picklist field
// is never touched while its list is unavailable (still loading, or no picklist.read), so it keeps the loaded id.
// What a pick fills depends on the kind (roadmap 1.12 PR 8): the street and the address only where a location is found by them, an
// intersection's two streets only from an intersection, and for a described place or a bare point the area around it.
import type { LocationFormValues } from '../locationForm';
import type { LocationKind } from '../sections/kind';
import { pointText } from '../sections/point';
import { twoStreets } from '../twoStreets';
import { parseStreet, type PicklistValue } from '../parseStreet';

export interface PlaceComponent {
  types: string[];
  longText?: string | null;
  shortText?: string | null;
}

export interface PickedPlace {
  components: PlaceComponent[];
  lat?: number | undefined;
  lng?: number | undefined;
  formattedAddress?: string | null | undefined;
  /** Where the point is from: `Geocoder` for an address search, `MapPin` for a place somebody pointed at. */
  source?: 'Geocoder' | 'MapPin' | undefined;
  /** How close a geocoder's match is (GeocodeQualities). */
  quality?: string | undefined;
}

export interface Picklists {
  directions: readonly PicklistValue[];
  streetTypes: readonly PicklistValue[];
  states: readonly PicklistValue[];
  countries: readonly PicklistValue[];
}

/** Google names a US county "Collin County"; the field is its name alone. A parish or a borough keeps its word. */
const countyName = (name: string | undefined) => name?.replace(/ County$/i, '');

export function placeFields(place: PickedPlace, lists: Picklists, kind: LocationKind): Partial<LocationFormValues> {
  const get = (type: string, short = false) => {
    const c = place.components.find((x) => x.types.includes(type));
    const text = short ? (c?.shortText ?? c?.longText) : (c?.longText ?? c?.shortText);
    return text?.trim() || undefined;
  };
  const byCode = (items: readonly PicklistValue[], code: string | undefined) =>
    code ? items.find((i) => i.value.toLowerCase() === code.toLowerCase())?.id : undefined;

  const out: Partial<LocationFormValues> = {};
  const set = <K extends keyof LocationFormValues>(key: K, value: LocationFormValues[K] | undefined) => {
    if (value !== undefined) out[key] = value;
  };

  const hasAddress = kind === 'Address' || kind === 'NamedPlace';
  const route = hasAddress ? get('route') : undefined;
  // The street's own parts: with a new street, what Google leaves out is cleared rather than kept from the old one.
  const streetPart = (value: string | undefined) => (route ? (value ?? '') : value);
  const canPick = (items: readonly PicklistValue[]) => items.length > 0;

  if (hasAddress) {
    set('streetNumber', streetPart(get('street_number')));
    set('aptSuite', streetPart(get('subpremise')));
    if (route) set('unitType', '');
    set('address', place.formattedAddress?.trim() || undefined);
  }
  set('city', get('locality') ?? get('postal_town') ?? get('sublocality'));
  set('zip', get('postal_code'));
  set('county', countyName(get('administrative_area_level_2')));
  if (canPick(lists.states)) set('stateId', byCode(lists.states, get('administrative_area_level_1', true)));
  if (canPick(lists.countries)) set('countryId', byCode(lists.countries, get('country', true)));
  if (place.lat !== undefined && place.lng !== undefined) {
    // Six decimals (about 10 cm), as the server keeps them.
    const [latitude, longitude] = [place.lat.toFixed(6), place.lng.toFixed(6)];
    set('latitude', latitude);
    set('longitude', longitude);
    // From the numbers in the boxes: Google gives seven decimals, and the last can round another way than toFixed does.
    set('pointFrom', pointText({ lat: Number(latitude), lng: Number(longitude) }));
    set('pointSource', place.source ?? 'MapPin');
    set('pointQuality', place.quality ?? '');
  }

  if (route) {
    const parsed = parseStreet(route, lists.directions, lists.streetTypes);
    set('streetAddress', parsed.streetName);
    if (canPick(lists.directions)) {
      set('preDirectionId', parsed.preDirectionId ?? '');
      set('postDirectionId', parsed.postDirectionId ?? '');
    }
    if (canPick(lists.streetTypes)) set('streetTypeId', parsed.streetTypeId ?? '');
  }

  const corner = kind === 'Intersection' ? twoStreets(get('intersection') ?? '') : null;
  if (corner) {
    const [first, second] = corner.map((s) => parseStreet(s, lists.directions, lists.streetTypes));
    set('streetAddress', first?.streetName);
    set('crossStreetName', second?.streetName);
    if (canPick(lists.directions)) {
      set('preDirectionId', first?.preDirectionId ?? '');
      set('postDirectionId', first?.postDirectionId ?? '');
      set('crossPreDirectionId', second?.preDirectionId ?? '');
      set('crossPostDirectionId', second?.postDirectionId ?? '');
    }
    if (canPick(lists.streetTypes)) {
      set('streetTypeId', first?.streetTypeId ?? '');
      set('crossStreetTypeId', second?.streetTypeId ?? '');
    }
  }
  return out;
}
