// Why a location is in the review queue (roadmap 1.12, D26), in words, with what settles each reason; and the queue's tabs, which group
// the seven. No text says that a report is why a location is listed: the reader may be one who may not open that report.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { ReviewQueueItem, ReviewQueuePage } from './api';

export const reviewReasons = {
  NoteLapsed: { label: 'Hazard note out of view', toDo: 'review it or remove it' },
  NoteDue: { label: 'Hazard note due for review', toDo: 'review it or remove it' },
  Unverified: { label: 'Nobody has verified it', toDo: 'check it and verify it' },
  PossibleIntersection: { label: 'May be two streets typed as one', toDo: 'save it as an intersection, or verify it' },
  CoordinatesUnreadable: { label: 'Its coordinates cannot be read', toDo: 'give the point, or take the text away' },
  NoCoordinates: { label: 'No coordinates, so its area is not known', toDo: 'give the point' },
  OutsideAreas: { label: "Outside all of your agency's areas", toDo: 'correct the point, or verify it' },
} as const;
export type ReviewReason = keyof typeof reviewReasons;

const isReason = (reason: string): reason is ReviewReason => Object.hasOwn(reviewReasons, reason);
export const reasonsOf = (item: ReviewQueueItem) => item.reasons.filter(isReason);

/** What a verification settles. The others stay until their note, their point or their text is seen to. */
const settledByVerifying: readonly string[] = ['Unverified', 'PossibleIntersection', 'OutsideAreas'];
export const canVerifyFor = (item: ReviewQueueItem) => item.reasons.some((r) => settledByVerifying.includes(r));
export const hasNoteReason = (item: ReviewQueueItem) => item.reasons.some((r) => r === 'NoteLapsed' || r === 'NoteDue');

export const reviewTabs = [
  { key: 'all', label: 'All', reasons: undefined },
  { key: 'notes', label: 'Hazard notes', reasons: ['NoteLapsed', 'NoteDue'] },
  { key: 'unverified', label: 'Not verified', reasons: ['Unverified'] },
  { key: 'address', label: 'Address or point', reasons: ['PossibleIntersection', 'CoordinatesUnreadable'] },
  { key: 'areas', label: 'No area', reasons: ['NoCoordinates', 'OutsideAreas'] },
] as const satisfies readonly { key: string; label: string; reasons: readonly ReviewReason[] | undefined }[];
export type ReviewTab = (typeof reviewTabs)[number]['key'];

/** The queue's search parameters: the tab and the page, every one optional, a bad value falling back to its default. */
export const reviewSearch = z.object({
  show: z
    .enum(reviewTabs.map((t) => t.key) as [ReviewTab, ...ReviewTab[]])
    .optional()
    .catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});
export type ReviewSearch = z.infer<typeof reviewSearch>;

/**
 * The page as it reads once one of its locations was verified: without the reasons that settles, and without the location where the tab
 * then has none left for it.
 */
export function afterVerifying(
  page: ReviewQueuePage,
  verified: ReviewQueueItem['location'],
  asked: readonly string[] | undefined,
): ReviewQueuePage {
  const items = page.items.flatMap((item) => {
    if (item.location.id !== verified.id) return [item];
    const reasons = item.reasons.filter((r) => !settledByVerifying.includes(r));
    return reasons.some((r) => !asked || asked.includes(r)) ? [{ location: verified, reasons }] : [];
  });
  return { ...page, items, totalCount: page.totalCount - (page.items.length - items.length) };
}
