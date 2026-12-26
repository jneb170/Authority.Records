// The contact list's search parameters: validated, every one optional, a bad value falling back to its default. All are
// codes, picklist ids, dates of the contacts and yes-or-no choices, so all are in the URL and a list can be bookmarked,
// shared and restored with Back. There is no typed filter: a person, a plate or a place is looked for
// on the search's own screen (contactSearch.ts).
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { FieldContactKind, FieldContactListParams, FieldContactStatus } from './api';
import { kinds } from './labels';
import { everythingParam } from '../../lists/listSettings';

const isoDate = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/)
  .optional()
  .catch(undefined);
const flag = z.literal(true).optional().catch(undefined);

export const fieldContactListSearch = z.object({
  ...everythingParam,
  kind: z
    .enum(kinds.map((k) => k.id) as [FieldContactKind, ...FieldContactKind[]])
    .optional()
    .catch(undefined),
  reasonId: z.string().uuid().optional().catch(undefined),
  // One of the state's codes; one the state does not have finds nothing.
  stopReason: z.string().max(40).optional().catch(undefined),
  status: z
    .enum(['Draft', 'Submitted'] satisfies [FieldContactStatus, ...FieldContactStatus[]])
    .optional()
    .catch(undefined),
  waiting: flag,
  mine: flag,
  noStopData: flag,
  from: isoDate,
  to: isoDate,
  deleted: flag,
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type FieldContactListSearch = z.infer<typeof fieldContactListSearch>;

export const withDefaults = (s: FieldContactListSearch): FieldContactListParams => ({
  ...s,
  waiting: s.waiting ?? false,
  mine: s.mine ?? false,
  noStopData: s.noStopData ?? false,
  deleted: s.deleted ?? false,
  page: s.page ?? 1,
  size: s.size ?? 50,
});

/** The parameters as the address holds them: a choice not made is left out. */
export const toSearch = (p: FieldContactListParams): FieldContactListSearch => ({
  ...p,
  waiting: p.waiting || undefined,
  mine: p.mine || undefined,
  noStopData: p.noStopData || undefined,
  deleted: p.deleted || undefined,
  page: p.page === 1 ? undefined : p.page,
  size: p.size === 50 ? undefined : p.size,
});
