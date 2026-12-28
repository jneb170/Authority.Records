// The Locations list's search parameters: validated, every one optional, a bad value falling back to its default.
// The state, kind and area (codes), sort and page are URL parameters; what is typed (the address, block, city, ZIP, names and point) is
// kept in the history entry's state and sent in a POST body (components/typedSearch.ts), so an address is never in a URL.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { LocationSort, type LocationListParams } from './api';
import { locationKinds } from './sections/kind';
import { pastedPair } from './sections/point';

// A kept "4521" or "75074" may read back as a number; it is still text to search for. Longer than
// GetLocationsPageQueryValidator allows would be a 400, so it falls back to no filter instead.
const text = (max: number) =>
  z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(max)).optional().catch(undefined);

/** A street number of the block filter; more digits than this are a 400 (GetLocationsPageQueryValidator). */
const streetNumber = z.number().int().min(0).max(999_999_999).optional().catch(undefined);
const distance = z.number().int().min(10).max(5000).optional().catch(undefined);

/** The list's key in the history entry's typed search. */
export const typedLocationList = 'locations';

/** What is typed, from the history entry's state: checked as the URL is, as state can come from an older version. */
export const locationTypedSearch = z.object({
  q: text(200),
  city: text(100),
  zip: text(10),
  place: text(200),
  from: streetNumber,
  to: streetNumber,
  cross: text(200),
  near: text(60),
  within: distance,
});
export type LocationTypedSearch = z.infer<typeof locationTypedSearch>;
export const locationTypedKeys = Object.keys(locationTypedSearch.shape) as (keyof LocationTypedSearch)[];

/** The typed search kept in a history entry, read back; none when there is none. */
export const readLocationTyped = (state: unknown): LocationTypedSearch =>
  locationTypedSearch.catch({}).parse(state ?? {});

// Every URL parameter is optional (a bare /locations is valid); a bad value falls back to its default.
export const locationListSearch = z.object({
  // Any GUID the server accepts (z.uuid() would refuse one without RFC version and variant bits).
  state: z.guid().optional().catch(undefined),
  kind: z
    .enum(locationKinds.map((k) => k.id) as [string, ...string[]])
    .optional()
    .catch(undefined),
  // An area of one of the agency's layers: a code of its geofile, as the state is one of its picklist.
  layer: z.guid().optional().catch(undefined),
  area: text(20),
  sort: z
    .enum(Object.values(LocationSort) as [string, ...string[]])
    .optional()
    .catch(undefined),
  desc: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

/** Whether the list is of the locations near a point: a point and a distance, both readable. */
export const isNear = (p: Pick<LocationListParams, 'near' | 'within'>) => Boolean(p.within && pastedPair(p.near));

/**
 * The list's defaults: newest record first, 50 a page (ListPaging.DefaultPageSize), as on the classic list; the nearest first when it is
 * of the locations near a point. A sort by distance from no point is a 400, so an address that keeps one falls back too.
 */
export function withDefaults(s: z.infer<typeof locationListSearch> & LocationTypedSearch): LocationListParams {
  const near = isNear(s);
  const sort = s.sort === LocationSort.distance && !near ? undefined : s.sort;
  return {
    ...s,
    sort: sort ?? (near ? LocationSort.distance : LocationSort.recordNumber),
    desc: s.desc ?? (sort !== undefined || !near),
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}
