// The Users list's search parameters: the page and its size, validated, a bad value falling back to its default. Nothing
// typed, so both may live in the URL.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';

export const usersSearch = z.object({
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type UsersSearch = z.infer<typeof usersSearch>;

export interface UsersListParams {
  page: number;
  size: number;
}

/** The first page, 50 a page (ListPaging.DefaultPageSize). */
export const withDefaults = (s: UsersSearch): UsersListParams => ({ page: s.page ?? 1, size: s.size ?? 50 });
