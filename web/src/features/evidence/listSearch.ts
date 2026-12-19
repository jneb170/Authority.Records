// The evidence list's search parameters: validated, every one optional, a bad value falling back to its default. Only
// codes and ids are here (a status, a reason, a location, a report): nothing typed about a person is ever one of them.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { EvidenceSort, EvidenceTabs, type EvidenceListParams } from './api';
import { reasons, statuses } from './labels';

const guid = z
  .string()
  .regex(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i)
  .optional()
  .catch(undefined);

export const evidenceListSearch = z.object({
  tab: z.enum(EvidenceTabs).optional().catch(undefined),
  status: z
    .enum(statuses as [string, ...string[]])
    .optional()
    .catch(undefined),
  reason: z
    .enum(reasons as [string, ...string[]])
    .optional()
    .catch(undefined),
  location: guid,
  ownerType: z.enum(['Incident', 'Arrest', 'Citation']).optional().catch(undefined),
  ownerId: guid,
  sort: z
    .enum(Object.values(EvidenceSort) as [string, ...string[]])
    .optional()
    .catch(undefined),
  desc: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type EvidenceListSearch = z.infer<typeof evidenceListSearch>;

/**
 * The list's defaults: every item the user may see, newest intake first (the server's default), 50 a page. On the overdue tab
 * the oldest due date comes first, since that is the one to chase.
 */
export function withDefaults(s: EvidenceListSearch): EvidenceListParams {
  const tab = s.tab ?? 'all';
  const sort = s.sort ?? (tab === 'overdue' ? EvidenceSort.due : EvidenceSort.intake);
  return {
    tab,
    status: s.status as EvidenceListParams['status'],
    reason: s.reason as EvidenceListParams['reason'],
    location: s.location,
    ownerType: s.ownerId ? (s.ownerType ?? 'Incident') : undefined,
    ownerId: s.ownerId,
    sort,
    desc: s.desc ?? sort !== EvidenceSort.due,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

export type EvidenceFilters = Pick<EvidenceListParams, 'status' | 'reason' | 'location'>;

export const noFilters: EvidenceFilters = { status: undefined, reason: undefined, location: undefined };

export function hasFilters(p: EvidenceFilters): boolean {
  return Boolean(p.status || p.reason || p.location);
}
