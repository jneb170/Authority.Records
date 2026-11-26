// The Locations list's search parameters: validated, every one optional, a bad value falling back to its default.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { LocationSort, type LocationListParams } from './api';

// A typed or bookmarked ?q=4521 or ?zip=75074 arrives as a number; it is still text to search for. Longer than
// GetLocationsPageQueryValidator allows would be a 400, so it falls back to no filter instead.
const text = (max: number) =>
  z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(max)).optional().catch(undefined);

// Every parameter is optional in the URL (a bare /locations is valid); a bad value falls back to its default.
export const locationListSearch = z.object({
  q: text(200),
  city: text(100),
  // Any GUID the server accepts (z.uuid() would refuse one without RFC version and variant bits).
  state: z.guid().optional().catch(undefined),
  zip: text(10),
  place: text(200),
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
export function withDefaults(s: z.infer<typeof locationListSearch>): LocationListParams {
  return {
    ...s,
    sort: s.sort ?? LocationSort.recordNumber,
    desc: s.desc ?? true,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}
