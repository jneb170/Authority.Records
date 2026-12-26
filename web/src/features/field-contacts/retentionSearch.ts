// The retention queue's address: which tab, and its page. All codes, so all in the URL.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';

const pageNumber = z.number().int().min(1).optional().catch(undefined);
const pageSize = z
  .number()
  .refine((n) => (pageSizes as readonly number[]).includes(n))
  .optional()
  .catch(undefined);

/** A queue's page alone (the review queue). */
export const pageSearch = z.object({ page: pageNumber, size: pageSize });

export const retentionSearch = z.object({
  tab: z.enum(['expired', 'held', 'proposed', 'disposed']).optional().catch(undefined),
  page: pageNumber,
  size: pageSize,
});
export type RetentionTab = NonNullable<z.infer<typeof retentionSearch>['tab']>;
export interface RetentionParams {
  tab: RetentionTab;
  page: number;
  size: number;
}
export const retentionParams = (s: z.infer<typeof retentionSearch>): RetentionParams => ({
  tab: s.tab ?? 'expired',
  page: s.page ?? 1,
  size: s.size ?? 50,
});
