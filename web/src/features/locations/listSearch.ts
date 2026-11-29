// The Locations list's search parameters: validated, every one optional, a bad value falling back to its default.
// The state (a code), sort and page are URL parameters; what is typed (the address, city, ZIP and place name) is kept in
// the history entry's state and sent in a POST body (components/typedSearch.ts), so an address is never in a URL.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { LocationSort, type LocationListParams } from './api';

// A kept "4521" or "75074" may read back as a number; it is still text to search for. Longer than
// GetLocationsPageQueryValidator allows would be a 400, so it falls back to no filter instead.
const text = (max: number) =>
  z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(max)).optional().catch(undefined);

/** The list's key in the history entry's typed search. */
export const typedLocationList = 'locations';

/** What is typed, from the history entry's state: checked as the URL is, as state can come from an older version. */
export const locationTypedSearch = z.object({
  q: text(200),
  city: text(100),
  zip: text(10),
  place: text(200),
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

/** The list's defaults: newest record first, 50 a page (ListPaging.DefaultPageSize), as on the classic list. */
export function withDefaults(s: z.infer<typeof locationListSearch> & LocationTypedSearch): LocationListParams {
  return {
    ...s,
    sort: s.sort ?? LocationSort.recordNumber,
    desc: s.desc ?? true,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}
