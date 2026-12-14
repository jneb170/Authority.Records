// The street name of a typed street, without the words every address carries (a direction, a street type).

// Every direction and street-type word, long and short, whatever the agency's picklists hold: matching must not
// depend on which items an agency has (or on the user being allowed to read them).
const directionWords = new Set(
  'n s e w ne nw se sw north south east west northeast northwest southeast southwest'.split(' '),
);
const streetTypeWords = new Set(
  (
    'st street ave av avenue blvd boulevard dr drive ct court ln lane pl place rd road hwy highway pkwy parkway ' +
    'way cir circle trl trail ter terrace expy expressway fwy freeway pike loop sq square cv cove pt point ' +
    'aly alley xing crossing bnd bend run row walk path'
  ).split(' '),
);

/**
 * The street name to match on: periods dropped ("N. Maple Ave."), then a leading direction, a trailing direction and
 * a trailing street type taken off, but never all of it ("North Ave" is the street North). `withDirection` keeps the
 * leading direction, as a street name stored with it begins.
 */
export function matchStreet(street: string): { name: string; withDirection: string } {
  const tokens = street
    .split(/\s+/)
    .map((t) => t.replace(/\./g, ''))
    .filter(Boolean);
  const lower = tokens.map((t) => t.toLowerCase());
  let start = 0;
  let end = tokens.length - 1;
  const isType = (i: number) => streetTypeWords.has(lower[i] as string);
  const isDirection = (i: number) => directionWords.has(lower[i] as string);
  // A leading direction, when some word after it is not a street type ("N NW" is a street named NW; "North Ave" is
  // a street named North).
  if (tokens.length > 1 && isDirection(0) && lower.slice(1).some((w) => !streetTypeWords.has(w))) start = 1;
  if (start < end && isDirection(end)) end--;
  if (start < end && isType(end)) end--;
  return { name: tokens.slice(start, end + 1).join(' '), withDirection: tokens.slice(0, end + 1).join(' ') };
}
