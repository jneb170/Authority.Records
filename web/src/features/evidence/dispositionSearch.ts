// The disposition queue's search parameters (roadmap 1.11, D14; PR 10b): its tab, the kind, one item's requests, sort and page; and the
// tag a new request starts with. Validated, every one optional, a bad value falling back to its default; codes, ids and tags only.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { DispositionListParams } from './dispositionApi';
import { dispositionKindLabels, dispositionStatusLabels } from './labels';

const codes = (labels: Record<string, string>) =>
  z
    .enum(Object.keys(labels) as [string, ...string[]])
    .optional()
    .catch(undefined);

/** The server's sort keys (EvidenceDispositionSortFields). */
export const DispositionSort = { requested: 'requested', number: 'number' } as const;

/** The tab of what waits for the user's own sign-off as case officer; the other tabs are the statuses. */
export const mySignOffs = 'mine';

export const dispositionTabs: Record<string, string> = {
  [mySignOffs]: 'My sign-offs',
  ...dispositionStatusLabels,
  Approved: 'Approved, to carry out',
};

export const dispositionListSearch = z.object({
  tab: codes(dispositionTabs),
  kind: codes(dispositionKindLabels),
  item: z
    .string()
    .regex(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i)
    .optional()
    .catch(undefined),
  sort: codes(DispositionSort),
  desc: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type DispositionListSearch = z.infer<typeof dispositionListSearch>;

/** The queue's defaults: every request the user may read, the newest first, 50 a page. */
export const dispositionsWithDefaults = (s: DispositionListSearch): DispositionListParams => ({
  mySignOff: s.tab === mySignOffs,
  status: s.tab === mySignOffs ? undefined : (s.tab as DispositionListParams['status']),
  kind: s.kind as DispositionListParams['kind'],
  item: s.item,
  sort: s.sort ?? DispositionSort.requested,
  desc: s.desc ?? true,
  page: s.page ?? 1,
  size: s.size ?? 50,
});

/** A new request may start with an item's tag, a code on a bag. */
export const newDispositionSearch = z.object({ tag: z.string().max(60).optional().catch(undefined) });
