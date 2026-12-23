// The Arrests list's search parameters: validated, every one optional, a bad value falling back to its default.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { ArrestSort, type ArrestListParams } from './api';
import { everythingParam } from '../../lists/listSettings';

// GetArrestsPageQueryValidator: status at most 50. Longer would be a 400, so it falls back to no filter. The suspect's
// name is not a URL parameter: it is kept in the history entry's state and sent in a POST body
// (components/typedSearch.ts), so a name never travels in an address.
const text = (max: number) =>
  z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(max)).optional().catch(undefined);

const date = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/)
  .optional()
  .catch(undefined);

/** The list's key in the history entry's typed search (the suspect's name, `q`). */
export const typedArrestList = 'arrests';

/**
 * The typed search, from the history entry's state: checked as the URL is, as state can come from an older version or
 * a link (GetArrestsPageQueryValidator: a suspect at most 100 characters; longer would be a 400, so no filter).
 */
export const arrestTypedSearch = z.object({ q: text(100) });
export const arrestTypedKeys = Object.keys(arrestTypedSearch.shape);
export const readArrestTyped = (state: unknown) => arrestTypedSearch.catch({}).parse(state ?? {});

export const arrestListSearch = z.object({
  ...everythingParam,
  from: date,
  to: date,
  status: text(50),
  stopDataMissing: z.boolean().optional().catch(undefined),
  trackingMissing: z.boolean().optional().catch(undefined),
  magistrateDue: z.boolean().optional().catch(undefined),
  pastCustodyLimit: z.boolean().optional().catch(undefined),
  juvenileDue: z.boolean().optional().catch(undefined),
  sort: z
    .enum(Object.values(ArrestSort) as [string, ...string[]])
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
export function withDefaults(s: z.infer<typeof arrestListSearch>): ArrestListParams {
  return {
    ...s,
    sort: s.sort ?? ArrestSort.recordNumber,
    desc: s.desc ?? true,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

/** The statuses an arrest can have (RecordStatus; arrests have no void). */
export const arrestStatuses = ['Draft', 'Open', 'Closed', 'Archived'] as const;

/** The status filter's options: "Any", the four statuses, and a value from the URL that is none of them, as typed. */
export function statusOptions(current: string | undefined) {
  const options = [{ id: '', label: 'Any status' }, ...arrestStatuses.map((s) => ({ id: s, label: s }))];
  if (current && !arrestStatuses.some((s) => s.toLowerCase() === current.toLowerCase()))
    options.push({ id: current, label: `Contains “${current}”` });
  return options;
}
