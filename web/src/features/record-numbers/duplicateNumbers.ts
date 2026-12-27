// The page's search parameters: a bad value falls back to its default.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';

export const duplicateNumbersSearch = z.object({
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});
export type DuplicateNumbersSearch = z.infer<typeof duplicateNumbersSearch>;
