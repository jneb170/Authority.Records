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

/** "STE 400": the unit's type and number, as LocationAddressFormatter.Unit writes it; the number alone where nobody said what it numbers. */
export const unitText = (location: Pick<Location, 'unitType' | 'aptSuite'>) =>
  join(' ', [location.unitType, location.aptSuite]);

/** The street line with the apartment or suite: "4521 N Maple Ave, APT 4". */
export function streetWithUnit(location: AddressParts & Pick<Location, 'unitType' | 'aptSuite'>): string {
  return join(', ', [streetLine(location), unitText(location)]);
}

function join(separator: string, parts: (string | null | undefined)[]) {
  return parts
    .map((p) => p?.trim())
    .filter(Boolean)
    .join(separator);
}
