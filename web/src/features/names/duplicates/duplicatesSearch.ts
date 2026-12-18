// The search parameters of the possible duplicate queue and of the merge screen, validated, every one optional, a bad
// value falling back to its default. The queue's tab and page are in the URL, so it can be bookmarked and restored with
// Back; the merge screen's two record numbers are too, as the Blazor page's ?first=&second= were (a record's number, never
// anything typed about a person).
import { z } from 'zod';
import type { DuplicateStatus } from './duplicatesApi';

/** The tabs' URL words; the queue's own tab (Open) is the address without one. */
const statusWords = { dismissed: 'Dismissed', closed: 'Closed', merged: 'Merged' } as const;
type StatusWord = keyof typeof statusWords;

// A number, or digits the router left as text (a classic bookmark's "?first=010005", which the Blazor page read as 10005).
const recordNumber = z
  .preprocess(
    (v) => (typeof v === 'string' && /^\d{1,15}$/.test(v) ? Number(v) : v),
    z.number().int().min(1).max(Number.MAX_SAFE_INTEGER).optional(),
  )
  .catch(undefined);

export const duplicatesSearch = z.object({
  status: z
    .enum(Object.keys(statusWords) as [StatusWord, ...StatusWord[]])
    .optional()
    .catch(undefined),
  page: z.number().int().min(1).max(1_000_000).optional().catch(undefined),
});
export type DuplicatesSearch = z.infer<typeof duplicatesSearch>;

export interface DuplicatesView {
  status: DuplicateStatus;
  page: number;
}

export function duplicatesView(search: DuplicatesSearch): DuplicatesView {
  return { status: search.status ? statusWords[search.status] : 'Open', page: search.page ?? 1 };
}

/** The search of a view: no status for the queue's own tab, no page for the first. */
export function duplicatesSearchOf(view: DuplicatesView): DuplicatesSearch {
  const word = (Object.keys(statusWords) as StatusWord[]).find((w) => statusWords[w] === view.status);
  return { status: word, page: view.page > 1 ? view.page : undefined };
}

export const mergeSearch = z.object({ first: recordNumber, second: recordNumber });
export type MergeSearch = z.infer<typeof mergeSearch>;
