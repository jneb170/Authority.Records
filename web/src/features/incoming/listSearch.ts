// The review queue's URL: the view, the kind, the page and the suggestion open beside the list. Nothing typed is in it.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { views, type SuggestionKind } from './api';

export const queueSearch = z.object({
  view: z.enum(views).optional().catch(undefined),
  kind: z
    .enum(['NewReport', 'ReportChange'] satisfies SuggestionKind[])
    .optional()
    .catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
  item: z.guid().optional().catch(undefined),
});

export type QueueSearch = z.infer<typeof queueSearch>;

/** The suggestion to open after one is answered: the next that still waits, else the first on the page. */
export function nextAfter(
  before: readonly { id: string }[],
  answeredId: string,
  after: readonly { id: string }[],
): string | undefined {
  const left = new Set(after.map((s) => s.id));
  left.delete(answeredId);
  const at = before.findIndex((s) => s.id === answeredId);
  const following = at < 0 ? [] : before.slice(at + 1);
  return following.find((s) => left.has(s.id))?.id ?? after.find((s) => s.id !== answeredId)?.id;
}
