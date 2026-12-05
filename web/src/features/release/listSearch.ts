// The queue's search parameters: validated, every one optional, a bad value falling back to its default. Each is a code
// (a status, a due window, "mine"), the page or its size: nothing typed, so all of it may live in the URL.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { ReleaseListParams, StatusChoice } from './api';
import { dueWindows, requestStatuses, type DueWindow } from './labels';

const statusValues = ['NotClosed', 'All', ...requestStatuses] as const;

export const releaseListSearch = z.object({
  status: z
    .enum(statusValues as unknown as [StatusChoice, ...StatusChoice[]])
    .optional()
    .catch(undefined),
  due: z
    .enum(dueWindows as unknown as [DueWindow, ...DueWindow[]])
    .optional()
    .catch(undefined),
  mine: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type ReleaseListSearch = z.infer<typeof releaseListSearch>;

/** The queue's defaults: every request not closed, any date, anyone's, 50 a page (D9: the log's default view). */
export function withDefaults(s: ReleaseListSearch): ReleaseListParams {
  return {
    status: s.status ?? 'NotClosed',
    due: s.due ?? 'All',
    mine: s.mine ?? false,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

export const hasFilters = (p: Pick<ReleaseListParams, 'status' | 'due' | 'mine'>) =>
  p.status !== 'NotClosed' || p.due !== 'All' || p.mine;
