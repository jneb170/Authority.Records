// Search before create (rms-data-entry: duplicate master records are the most expensive data-quality problem an RMS
// has). The new-location form asks the index for the street it is about to create, once each time the user leaves
// the street or city field, never per keystroke. It never blocks the create: two units at one address are separate
// records. The match is a contains on "number street" or the street name, so it over-matches rather than misses; a
// proper server-side check is an API gap (Documents/specs/web-locations.md).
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
 * What to search for: "number street name" (or the street name alone), with a leading direction and a trailing
 * street type or post-direction taken off, since the index may hold those as picklist items rather than in the name.
 * Null when there is not yet a street and a city to look for.
 */
export function matchQuery(
  c: MatchCriteria,
  directions: readonly PicklistValue[],
  streetTypes: readonly PicklistValue[],
): { addressContains: string; city: string } | null {
  const city = c.city.trim();
  const name = parseStreet(c.streetAddress, directions, streetTypes).streetName ?? c.streetAddress.trim();
  if (!city || !name) return null;
  const addressContains = [c.streetNumber.trim(), name].filter(Boolean).join(' ').slice(0, 200);
  return { addressContains, city: city.slice(0, 100) };
}

const shown = 5;

export function PossibleMatches({ query }: { query: { addressContains: string; city: string } | null }) {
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
              PageSize: shown,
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
  const items = data?.items ?? [];
  const total = data?.totalCount ?? 0;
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
            : total === 1
              ? '1 location may be this one. Open it instead of creating a duplicate.'
              : `${total} locations may be this one. Open one instead of creating a duplicate.`}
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
          <Link to="/locations" search={{ q: query.addressContains, city: query.city }}>
            See all {total} in the list
          </Link>
        </p>
      )}
    </section>
  );
}
