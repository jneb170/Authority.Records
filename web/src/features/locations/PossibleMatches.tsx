// Search before create (rms-data-entry: duplicate master records are the most expensive data-quality problem an RMS
// has). The new-location form asks the index for the street it is about to create, once each time the user leaves
// the street or city field, never per keystroke. It never blocks the create: two units at one address are separate
// records. It over-matches rather than misses; a proper server-side check waits for roadmap 1.12
// (Documents/specs/web-locations.md).
//
// The server matches `addressContains` as a contains on the street name, or on "number street name" as one string
// (GetLocationsPageHandler). A location may be stored with its direction and type in the street name ("N Maple Ave")
// or as picklist items around a bare name ("Maple"), so the check asks:
//   - the bare street name in the city, which both ways of storing contain (the street, up to 50 rows);
//   - with a number, "number name" and "number direction name", which find that number however long the street is.
import { useQueries } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { api, unwrap } from '../../api/client';
import { typedSearchState } from '../../components/typedSearch';
import { typedLocationList } from './listSearch';
import { locationKeys, type Location } from './api';
import { streetLine } from './address';
import styles from './locations.module.css';

export interface MatchCriteria {
  streetNumber: string;
  streetAddress: string;
  city: string;
}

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

export interface MatchQuery {
  city: string;
  /** The bare street name. */
  name: string;
  streetNumber: string;
  /** The "number street" searches, most exact first; empty without a number. */
  numbered: string[];
}

/** What to search for, or null when there is not yet a street and a city to look for. */
export function matchQuery(c: MatchCriteria): MatchQuery | null {
  const city = c.city.trim().slice(0, 100);
  const { name, withDirection } = matchStreet(c.streetAddress);
  if (!city || !name) return null;
  const streetNumber = c.streetNumber.trim();
  const numbered = streetNumber
    ? [...new Set([`${streetNumber} ${name}`, `${streetNumber} ${withDirection}`])].map((s) => s.slice(0, 200))
    : [];
  return { city, name: name.slice(0, 200), streetNumber, numbered };
}

const atNumber = (streetNumber: string) => (l: { streetNumber?: string | null }) =>
  (l.streetNumber ?? '').trim().toLowerCase() === streetNumber.toLowerCase();

/**
 * One list from the searches: the numbered searches' rows first, then the street's, each location once; within the
 * street's rows, those at the typed number first, the server's order otherwise.
 */
export function mergeMatches<T extends { id: string; streetNumber?: string | null }>(
  numbered: readonly (readonly T[])[],
  street: readonly T[],
  streetNumber: string,
): T[] {
  const seen = new Set<string>();
  const out: T[] = [];
  const same = streetNumber ? atNumber(streetNumber) : () => false;
  const ranked = [...street.filter(same), ...street.filter((l) => !same(l))];
  for (const l of [...numbered.flat(), ...ranked]) {
    if (seen.has(l.id)) continue;
    seen.add(l.id);
    out.push(l);
  }
  return out;
}

const shown = 5;
const streetRows = 50;
const numberedRows = 10;

const search = (addressContains: string, city: string, pageSize: number) => ({
  queryKey: locationKeys.matches(addressContains, city, pageSize),
  queryFn: ({ signal }: { signal: AbortSignal }) =>
    unwrap(() =>
      // POST /locations/search, so an address never travels in a URL (#342).
      api.POST('/api/v1/locations/search', {
        signal,
        body: { addressContains, city, sort: 'address', descending: false, page: 1, pageSize },
      }),
    ),
  staleTime: 30_000,
});

export function PossibleMatches({ query }: { query: MatchQuery | null }) {
  // No placeholder data: while a new street is looked up the panel says so, never the last street's matches.
  const results = useQueries({
    // Typed as a list: inferred as a tuple, the empty branch can make TypeScript read every result as `never`.
    queries: query
      ? [search(query.name, query.city, streetRows), ...query.numbered.map((n) => search(n, query.city, numberedRows))]
      : ([] as ReturnType<typeof search>[]),
  });

  // Nothing to look for yet, or the check is refused (a role that may create but not read): no panel at all.
  if (!query || results.some((r) => r.error)) return null;
  const looking = results.some((r) => r.data === undefined);
  const street = results[0]?.data;
  const all = mergeMatches(
    results.slice(1).map((r) => r.data?.items ?? []),
    street?.items ?? [],
    query.streetNumber,
  );
  const items: Location[] = all.slice(0, shown);
  const total = street?.totalCount ?? 0;
  const sameNumber = query.streetNumber ? all.filter(atNumber(query.streetNumber)).length : 0;
  const found = Math.max(total, all.length);

  return (
    <section className={styles.matches} aria-labelledby="matches-title">
      <h2 id="matches-title" className={styles.matchesTitle}>
        Already in the index
      </h2>
      <p role="status" className={styles.matchesCount}>
        {looking
          ? 'Looking for this address…'
          : found === 0
            ? `No location on ${query.name} in ${query.city} yet.`
            : `${found === 1 ? '1 location' : `${found} locations`} on ${query.name} in ${query.city}` +
              (query.streetNumber ? `, ${sameNumber} at number ${query.streetNumber}` : '') +
              '. If one is this place, open it instead of creating a duplicate.'}
      </p>
      {!looking && items.length > 0 && (
        <ul className={styles.matchList}>
          {items.map((l) => (
            <li key={l.id}>
              <Link to="/locations/$locationId" params={{ locationId: l.id }}>
                {streetLine(l)}
                {l.aptSuite ? `, ${l.aptSuite}` : ''}
              </Link>
              <span className={styles.matchMeta}>
                {[l.city, l.commonPlaceName, `#${l.recordNumber}`].filter(Boolean).join(' · ')}
              </span>
            </li>
          ))}
        </ul>
      )}
      {!looking && total > items.length && (
        <p className={styles.matchMeta}>
          <Link
            to="/locations"
            search={{ sort: 'address', desc: false }}
            // The street and city in the history entry's state, never the URL (components/typedSearch.ts).
            state={typedSearchState(typedLocationList, { q: query.name, city: query.city })}
          >
            See all {total} on {query.name} in the list
          </Link>
        </p>
      )}
    </section>
  );
}
