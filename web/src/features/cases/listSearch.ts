// The Cases page's search parameters: the tab, the page and the page size, validated, every one optional, a bad value
// falling back to its default. The typed search is not here: the API keeps typed text out of URLs (POST /cases/search),
// so it lives in the screen's state (Documents/specs/web-cases.md, decision 2).
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { CaseQueue } from './api';
import type { TabKey } from './queues';

export const tabKeys = [...(Object.keys(CaseQueue) as (keyof typeof CaseQueue)[]), 'tasks'] as const;

export const caseListSearch = z.object({
  // Left out, the page chooses a tab from the counts (queues.ts, defaultTab), and keeps choosing on reload. Read ignoring
  // case, as the classic list read it: a saved /cases?queue=… link arrives through its redirect (classic retirement A2).
  queue: z
    .preprocess(
      (v) => (typeof v === 'string' ? v.toLowerCase() : v),
      z.enum(tabKeys as unknown as [TabKey, ...TabKey[]]),
    )
    .optional()
    .catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type CaseListSearch = z.infer<typeof caseListSearch>;

/** 50 a page (ListPaging.DefaultPageSize), the first page. */
export function withDefaults(s: CaseListSearch): { queue: TabKey | undefined; page: number; size: number } {
  return { queue: s.queue, page: s.page ?? 1, size: s.size ?? 50 };
}
