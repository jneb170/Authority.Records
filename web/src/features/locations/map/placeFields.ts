// A place picked on the map (Google's address components, a point and its formatted address) as the location form's
// values. A value Google returns replaces the field; one it does not return leaves the field as it is, except that a
// new street (a route) replaces the whole street: its number, unit, directions and type are cleared when Google
// does not give them, so the old street's parts never stick to the new one. The street splits into directions, name
// and type by parseStreet; the state and country match the agency's picklist items by their code. A picklist field
// is never touched while its list is unavailable (still loading, or no picklist.read), so it keeps the loaded id.
import type { LocationFormValues } from '../locationForm';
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
}

export interface Picklists {
  directions: readonly PicklistValue[];
  streetTypes: readonly PicklistValue[];
  states: readonly PicklistValue[];
  countries: readonly PicklistValue[];
}

/** Coordinates as the form writes them: "latitude, longitude", six decimals (about 10 cm). */
export const formatCoordinates = (lat: number, lng: number) => `${lat.toFixed(6)}, ${lng.toFixed(6)}`;

export function placeFields(place: PickedPlace, lists: Picklists): Partial<LocationFormValues> {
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

  const route = get('route');
  // The street's own parts: with a new street, what Google leaves out is cleared rather than kept from the old one.
  const streetPart = (value: string | undefined) => (route ? (value ?? '') : value);
  const canPick = (items: readonly PicklistValue[]) => items.length > 0;

  set('streetNumber', streetPart(get('street_number')));
  set('aptSuite', streetPart(get('subpremise')));
  set('city', get('locality') ?? get('postal_town') ?? get('sublocality'));
  set('zip', get('postal_code'));
  if (canPick(lists.states)) set('stateId', byCode(lists.states, get('administrative_area_level_1', true)));
  if (canPick(lists.countries)) set('countryId', byCode(lists.countries, get('country', true)));
  set('address', place.formattedAddress?.trim() || undefined);
  if (place.lat !== undefined && place.lng !== undefined) set('coordinates', formatCoordinates(place.lat, place.lng));

  if (route) {
    const parsed = parseStreet(route, lists.directions, lists.streetTypes);
    set('streetAddress', parsed.streetName);
    if (canPick(lists.directions)) {
      set('preDirectionId', parsed.preDirectionId ?? '');
      set('postDirectionId', parsed.postDirectionId ?? '');
    }
    if (canPick(lists.streetTypes)) set('streetTypeId', parsed.streetTypeId ?? '');
  }
  return out;
}
