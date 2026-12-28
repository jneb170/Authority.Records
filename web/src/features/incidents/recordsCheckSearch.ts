// The address of Records' list of reports to check: the tab, the three filters, the page and its size, every one
// optional, a bad value falling back to its default. Nothing typed is a parameter.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { RecordsCheckListParams } from './review/recordsCheckApi';

export const recordsCheckSearch = z.object({
  // Left out: the reports to check.
  list: z.enum(['with-officer']).optional().catch(undefined),
  unit: z.guid().optional().catch(undefined),
  officer: z.guid().optional().catch(undefined),
  // Approved at least this many days ago.
  age: z.number().int().min(1).max(3650).optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type RecordsCheckSearch = z.infer<typeof recordsCheckSearch>;

/** The request a view sends: the first page, 50 a page (ListPaging.DefaultPageSize). */
export function toListParams(s: RecordsCheckSearch): RecordsCheckListParams {
  return {
    list: s.list === 'with-officer' ? 'WithOfficer' : 'ToCheck',
    unitId: s.unit,
    officerUserId: s.officer,
    approvedDaysAgo: s.age,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}
