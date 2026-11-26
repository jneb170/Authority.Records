// Search before create (rms-data-entry: duplicate master records are the most expensive data-quality problem an RMS
// has). The new-location form asks the index for the street it is about to create, once each time the user leaves
// the street or city field, never per keystroke. It never blocks the create: two units at one address are separate
// records. The server is asked for the street name (a contains match, so a stored "N Maple Ave" is found for a typed
// "Maple Avenue") in that city, and locations at the typed number are listed first: it over-matches rather than
// misses. A proper server-side check waits for roadmap 1.12 (Documents/specs/web-locations.md).
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { api, unwrap } from '../../api/client';
import { locationKeys } from './api';
import { streetLine } from './address';
import { parseStreet, type PicklistValue } from './parseStreet';
import styles from './locations.module.css';

export interface MatchCriteria {
  streetNumber: string;
  streetAddress: string;
  city: string;
}

/**
 * What to search for: the street name, with a leading direction and a trailing street type or post-direction taken
 * off, since the index may hold those in the name or as picklist items. The number is not searched for, because the
 * server matches "number street" as one string ("4521 N Maple Ave" does not contain "4521 Maple"); locations at the
 * typed number are put first instead. Null when there is not yet a street and a city to look for.
 */
export function matchQuery(
  c: MatchCriteria,
  directions: readonly PicklistValue[],
  streetTypes: readonly PicklistValue[],
): { addressContains: string; city: string; streetNumber: string } | null {
  const city = c.city.trim();
  const name = parseStreet(c.streetAddress, directions, streetTypes).streetName ?? c.streetAddress.trim();
  if (!city || !name) return null;
  return { addressContains: name.slice(0, 200), city: city.slice(0, 100), streetNumber: c.streetNumber.trim() };
}

const atNumber = (streetNumber: string) => (l: { streetNumber?: string | null }) =>
  (l.streetNumber ?? '').trim().toLowerCase() === streetNumber.toLowerCase();

/** The locations at the typed number first, then the rest of the street, as the server sorted them. */
export function rankMatches<T extends { streetNumber?: string | null }>(items: readonly T[], streetNumber: string) {
  if (!streetNumber) return [...items];
  const same = atNumber(streetNumber);
  return [...items.filter(same), ...items.filter((l) => !same(l))];
}

const shown = 5;
// Enough of the street to find the typed number on it, still one small request.
const fetched = 25;

export function PossibleMatches({ query }: { query: ReturnType<typeof matchQuery> }) {
  const { data, error } = useQuery({
    queryKey: locationKeys.matches(query?.addressContains ?? '', query?.city ?? ''),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/locations', {
          signal,
          params: {
            query: {
              AddressContains: query?.addressContains,
              City: query?.city,
              Sort: 'address',
              Descending: false,
              Page: 1,
              PageSize: fetched,
            },
          },
        }),
      ),
    enabled: query !== null,
    placeholderData: keepPreviousData,
    staleTime: 30_000,
  });

  // Nothing to look for yet, or the check is refused (a role that may create but not read): no panel at all.
  if (!query || error) return null;
  const ranked = rankMatches(data?.items ?? [], query.streetNumber);
  const items = ranked.slice(0, shown);
  const total = data?.totalCount ?? 0;
  const sameNumber = query.streetNumber ? ranked.filter(atNumber(query.streetNumber)).length : 0;
  // Only the first `fetched` of a long street are looked at for the number; say so rather than undercount.
  const ofFirst = total > fetched ? ` among the first ${fetched}` : '';
  return (
    <section className={styles.matches} aria-labelledby="matches-title">
      <h2 id="matches-title" className={styles.matchesTitle}>
        Already in the index
      </h2>
      <p role="status" className={styles.matchesCount}>
        {data === undefined
          ? 'Looking for this address…'
          : total === 0
            ? `No location on ${query.addressContains} in ${query.city} yet.`
            : `${total === 1 ? '1 location' : `${total} locations`} on ${query.addressContains} in ${query.city}` +
              (query.streetNumber ? `, ${sameNumber} at number ${query.streetNumber}${ofFirst}` : '') +
              '. If one is this place, open it instead of creating a duplicate.'}
      </p>
      {items.length > 0 && (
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
      {total > items.length && (
        <p className={styles.matchMeta}>
          <Link to="/locations" search={{ q: query.addressContains, city: query.city, sort: 'address', desc: false }}>
            See all {total} in the list
          </Link>
        </p>
      )}
    </section>
  );
}
