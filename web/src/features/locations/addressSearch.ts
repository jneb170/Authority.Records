// What to ask the location index for when the user types a whole address ("909 E 14th St"). The server matches
// `addressContains` on the street name, on "number street name" as the street is stored, on either street of an
// intersection and on the place's names, and a street alone however it is written ("East 14th Street"). A number with a
// direction or type that is stored apart from the name still finds nothing ("909 14th" works, "909 E 14th St" does not).
// So the typed text is asked for first, followed by the same address with the direction and type taken off, the way the
// new-location duplicate check asks (`matchStreet`).
import { matchStreet } from './streetName';

/** The searches for what was typed: the text itself first, then the number and bare street name; each once. */
export function addressSearchTerms(typed: string): string[] {
  const text = typed.trim();
  const split = /^(\d+[A-Za-z]?(?:-\d+)?)\s+(.+)$/.exec(text);
  const number = split?.[1] ?? '';
  const street = split?.[2] ?? text;
  const { name, withDirection } = matchStreet(street);
  const terms = [text];
  if (name.length > 0) {
    terms.push(number ? `${number} ${name}` : name);
    if (number && withDirection !== name) terms.push(`${number} ${withDirection}`);
  }
  return [...new Set(terms.map((t) => t.trim().slice(0, 200)).filter((t) => t.length >= 2))];
}

/** The lists joined in order, each item once. */
export function mergeById<T extends { id: string }>(lists: readonly (readonly T[])[]): T[] {
  const seen = new Set<string>();
  const out: T[] = [];
  for (const item of lists.flat()) {
    if (seen.has(item.id)) continue;
    seen.add(item.id);
    out.push(item);
  }
  return out;
}
