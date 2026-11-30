// The NIBRS work queue's search parameters: the tab, the page and the page size, validated, every one optional, a bad
// value falling back to its default. Nothing typed is a parameter: the queue has no search.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { NibrsQueueParams, NibrsQueueStatus } from './api';

/** The tabs: every report in the queue, those to resubmit, and those to delete. */
export const queueTabs = ['all', 'resubmit', 'delete'] as const;
export type QueueTab = (typeof queueTabs)[number];

const statusOf: Record<QueueTab, NibrsQueueStatus | undefined> = {
  all: undefined,
  resubmit: 'ChangedSinceAcceptance',
  delete: 'DeletionNeeded',
};

export const nibrsQueueSearch = z.object({
  // Left out, the queue shows both statuses.
  queue: z
    .enum(queueTabs.filter((t) => t !== 'all') as [QueueTab, ...QueueTab[]])
    .optional()
    .catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type NibrsQueueSearch = z.infer<typeof nibrsQueueSearch>;

/** What the screen shows: its tab, the first page, 50 a page (ListPaging.DefaultPageSize). */
export interface NibrsQueueView {
  tab: QueueTab;
  page: number;
  size: number;
}

export function withDefaults(s: NibrsQueueSearch): NibrsQueueView {
  return { tab: s.queue ?? 'all', page: s.page ?? 1, size: s.size ?? 50 };
}

/** The request a view sends. */
export function toQueueParams(view: NibrsQueueView): NibrsQueueParams {
  return { status: statusOf[view.tab], page: view.page, size: view.size };
}
