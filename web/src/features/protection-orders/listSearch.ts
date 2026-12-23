// The protection order list's search parameters: validated, every one optional, a bad value falling back to its
// default. Nothing about a person is a parameter but a name id: the URL is kept in browser history and proxy logs.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { ProtectionOrderSort, type ProtectionOrderListParams } from './api';
import { sources, statusFilters, type OrderSource, type StatusFilter } from './labels';
import { everythingParam } from '../../lists/listSettings';

// GetProtectionOrdersPageQueryValidator: the search is at most the court case number's width (50). Longer would be a
// 400, so it falls back to no filter. A bookmarked ?q=1042 arrives as a number; it is still text to search for.
const searchText = z
  .union([z.string(), z.number()])
  .transform(String)
  .pipe(z.string().max(50))
  .optional()
  .catch(undefined);

export const protectionOrderListSearch = z.object({
  ...everythingParam,
  q: searchText,
  status: z
    .enum(statusFilters.map((s) => s.id) as [StatusFilter, ...StatusFilter[]])
    .optional()
    .catch(undefined),
  served: z.boolean().optional().catch(undefined),
  source: z
    .enum(sources as [OrderSource, ...OrderSource[]])
    .optional()
    .catch(undefined),
  nameId: z.string().uuid().optional().catch(undefined),
  sort: z
    .enum(Object.values(ProtectionOrderSort) as [string, ...string[]])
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

export type ProtectionOrderListSearch = z.infer<typeof protectionOrderListSearch>;

/**
 * The list's defaults: every status, the soonest expiry first (ProtectionOrderSortFields.Expires, ascending; orders
 * without a date last), 50 a page (ListPaging.DefaultPageSize). The status filter's "In force" is one choice away.
 */
export function withDefaults(s: ProtectionOrderListSearch): ProtectionOrderListParams {
  return {
    q: s.q,
    status: s.status,
    served: s.served,
    source: s.source,
    nameId: s.nameId,
    sort: s.sort ?? ProtectionOrderSort.expires,
    desc: s.desc ?? false,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}
