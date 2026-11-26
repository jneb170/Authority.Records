// How a location's address is written out, as LocationAddressFormatter.cs does it (issue #135): the server resolves
// the directions and street type into `streetLine`; when it could not, number and street name stand in.
import type { Location } from './api';

type AddressParts = Pick<Location, 'streetLine' | 'streetNumber' | 'streetAddress'>;

/** "4521 N Maple Ave" (LocationAddressFormatter.StreetLine). */
export function streetLine(location: AddressParts): string {
  if (location.streetLine?.trim()) return location.streetLine.trim();
  return join(' ', [location.streetNumber, location.streetAddress]);
}

/** "Plano, TX 75074": city, then the state's code when known and the ZIP. */
export function cityLine(location: Pick<Location, 'city' | 'zip'>, stateCode?: string): string {
  return join(', ', [location.city, join(' ', [stateCode, location.zip])]);
}

/** The street line with the apartment or suite: "4521 N Maple Ave, Apt 4". */
export function streetWithUnit(location: AddressParts & Pick<Location, 'aptSuite'>): string {
  return join(', ', [streetLine(location), location.aptSuite]);
}

function join(separator: string, parts: (string | null | undefined)[]) {
  return parts
    .map((p) => p?.trim())
    .filter(Boolean)
    .join(separator);
}
