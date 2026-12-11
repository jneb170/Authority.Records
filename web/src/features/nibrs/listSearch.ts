// The NIBRS work queue's search parameters: the tab, the page and the page size, validated, every one optional, a bad
// value falling back to its default. Nothing typed is a parameter: the queue has no search.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type {
  NibrsItemFilter,
  NibrsQueueParams,
  NibrsQueueStatus,
  NibrsSubmissionOutcome,
  NibrsSubmittedQueueParams,
} from './api';
import { submittedKindOf } from './labels';

/**
 * The tabs: every accepted report to resubmit or delete, those to resubmit, those to delete, then the three kinds of
 * submitted report (GET /nibrs/queue/submitted): awaiting the state's answer, rejected, rejected after acceptance.
 */
export const queueTabs = ['all', 'resubmit', 'delete', 'awaiting', 'rejected', 'rejectedAfter'] as const;
export type QueueTab = (typeof queueTabs)[number];

const statusOf: Partial<Record<QueueTab, NibrsQueueStatus | undefined>> = {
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

/** The request of a submission-kind tab, or undefined on a tab of the accepted reports. */
export function toSubmittedParams(view: NibrsQueueView): NibrsSubmittedQueueParams | undefined {
  const kind = submittedKindOf[view.tab];
  return kind ? { kind, page: view.page, size: view.size } : undefined;
}

// ----- Submissions (roadmap 1.15, PR 8) -------------------------------------------------------------------------------

/** The submissions list: its page and page size. */
export const nibrsSubmissionsSearch = z.object({
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});
export type NibrsSubmissionsSearch = z.infer<typeof nibrsSubmissionsSearch>;

/** A submission's item lists: in the file, held, and those the clerk may add to the next preparation. */
export const itemTabs = ['written', 'held', 'listed'] as const;
export type ItemTab = (typeof itemTabs)[number];

export const itemFilterOf: Record<ItemTab, NibrsItemFilter> = { written: 'Written', held: 'Held', listed: 'Listed' };

const outcomes = ['None', 'Pending', 'Accepted', 'AcceptedWithWarnings', 'Rejected', 'Withdrawn', 'Resolved'] as const;

/** A submission's page: the item list, its outcome filter, its page and page size. */
export const nibrsSubmissionSearch = z.object({
  // Left out, the items in the file.
  items: z
    .enum(itemTabs.filter((t) => t !== 'written') as [ItemTab, ...ItemTab[]])
    .optional()
    .catch(undefined),
  outcome: z.enum(outcomes).optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});
export type NibrsSubmissionSearch = z.infer<typeof nibrsSubmissionSearch>;

export interface NibrsSubmissionView {
  tab: ItemTab;
  /** Only on the items in the file: a held item has no outcome at the state. */
  outcome: NibrsSubmissionOutcome | undefined;
  page: number;
  size: number;
}

export function submissionViewOf(s: NibrsSubmissionSearch): NibrsSubmissionView {
  const tab = s.items ?? 'written';
  return { tab, outcome: tab === 'written' ? s.outcome : undefined, page: s.page ?? 1, size: s.size ?? 50 };
}
