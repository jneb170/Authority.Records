// The calls list's search parameters: codes, days, the sort and the page, each optional, a bad value falling back to its
// default. What is typed (a call number, an address) is not among them: it is kept in the history entry's state and sent
// in a POST body (components/typedSearch.ts, #342).
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { CallSort, type CallListParams, type ReportNeed } from './api';
import { everythingParam } from '../../lists/listSettings';

/** The list's key in the history entry's typed search (the text, `q`). */
export const typedCallList = 'calls';

const day = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/)
  .optional()
  .catch(undefined);

/** The typed search, checked as the URL is; longer than the server takes (GetCallsPageQueryValidator) is no filter. */
const typed = z.object({
  q: z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(100)).optional().catch(undefined),
});
export const readCallTyped = (state: unknown) => typed.catch({}).parse(state ?? {});

export const callListSearch = z.object({
  ...everythingParam,
  from: day,
  to: day,
  mine: z.literal(true).optional().catch(undefined),
  need: z
    .enum(['Needed', 'NotNeeded', 'NotSaid'] satisfies ReportNeed[])
    .optional()
    .catch(undefined),
  hasReport: z.boolean().optional().catch(undefined),
  sort: z
    .enum(Object.values(CallSort) as [string, ...string[]])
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

export type CallListSearch = z.infer<typeof callListSearch>;

/** The list's defaults: the newest call first, 50 a page. */
export const withDefaults = (s: CallListSearch): CallListParams => ({
  ...s,
  sort: s.sort ?? CallSort.received,
  desc: s.desc ?? true,
  page: s.page ?? 1,
  size: s.size ?? 50,
});
