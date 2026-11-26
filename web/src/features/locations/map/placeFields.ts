// A place picked on the map (Google's address components, a point and its formatted address) as the location form's
// values, as LocationDetails.razor's OnPlaceSelected fills them: a value Google returns replaces the field, one it
// does not return leaves the field as it is. The street splits into directions, name and type by parseStreet; the
// state and country match the agency's picklist items by their code.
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

  set('streetNumber', get('street_number'));
  set('aptSuite', get('subpremise'));
  set('city', get('locality') ?? get('postal_town') ?? get('sublocality'));
  set('zip', get('postal_code'));
  set('stateId', byCode(lists.states, get('administrative_area_level_1', true)));
  set('countryId', byCode(lists.countries, get('country', true)));
  set('address', place.formattedAddress?.trim() || undefined);
  if (place.lat !== undefined && place.lng !== undefined) set('coordinates', formatCoordinates(place.lat, place.lng));

  const route = get('route');
  if (route) {
    const parsed = parseStreet(route, lists.directions, lists.streetTypes);
    set('streetAddress', parsed.streetName);
    // The route is the whole street: a direction or type it does not have is cleared, not left from the old street
    // ("N Main St" picked as "Elm Ave" must not read "N Elm Ave"). A word that matched no item stays in the name.
    set('preDirectionId', parsed.preDirectionId ?? '');
    set('streetTypeId', parsed.streetTypeId ?? '');
    set('postDirectionId', parsed.postDirectionId ?? '');
  }
  return out;
}
