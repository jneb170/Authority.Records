// The incident list's URL search parameters: filters, sort and page, so a list view can be bookmarked, shared and
// restored with Back. In its own module so the route (routes.tsx) and the screen share the type without a cycle.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { IncidentSort, type IncidentListParams } from './api';
import { everythingParam } from '../../lists/listSettings';

// Every parameter is optional in the URL (a bare /incidents is valid); a bad value falls back to its default.
export const listSearch = z.object({
  ...everythingParam,
  // A typed or bookmarked ?q=12345 arrives as a number; it is still an incident number to search for.
  q: z.union([z.string(), z.number()]).transform(String).optional().catch(undefined),
  status: z.string().optional().catch(undefined),
  from: z
    .string()
    .regex(/^\d{4}-\d{2}-\d{2}$/)
    .optional()
    .catch(undefined),
  to: z
    .string()
    .regex(/^\d{4}-\d{2}-\d{2}$/)
    .optional()
    .catch(undefined),
  sort: z
    .enum(Object.values(IncidentSort) as [string, ...string[]])
    .optional()
    .catch(undefined),
  desc: z.boolean().optional().catch(undefined),
  deleted: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

/** The list's defaults: newest first, 50 a page (ListPaging.DefaultPageSize), as on the classic list. */
export function withDefaults(s: z.infer<typeof listSearch>): IncidentListParams {
  return { ...s, sort: s.sort ?? IncidentSort.created, desc: s.desc ?? true, page: s.page ?? 1, size: s.size ?? 50 };
}

export type IncidentListSearch = z.infer<typeof listSearch>;
