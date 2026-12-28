// The counts' search parameters (roadmap 1.11, D19): the list's filters, sort and page, and which of a count's tags its page
// shows. Validated, every one optional, a bad value falling back to its default; codes and ids only.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import type { InventoryListParams, InventoryView } from './inventoryApi';
import { inventoryKindLabels, inventoryShowLabels, inventoryStatusLabels } from './labels';

const codes = (labels: Record<string, string>) =>
  z
    .enum(Object.keys(labels) as [string, ...string[]])
    .optional()
    .catch(undefined);

const paging = {
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
};

/** The server's sort keys (EvidenceInventorySortFields). */
export const InventorySort = { opened: 'opened', number: 'number' } as const;

export const inventoryListSearch = z.object({
  status: codes(inventoryStatusLabels),
  kind: codes(inventoryKindLabels),
  location: z
    .string()
    .regex(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i)
    .optional()
    .catch(undefined),
  sort: codes(InventorySort),
  desc: z.boolean().optional().catch(undefined),
  ...paging,
});

export type InventoryListSearch = z.infer<typeof inventoryListSearch>;

/** The list's defaults: every count the user may read, the newest first, 50 a page. */
export const listWithDefaults = (s: InventoryListSearch): InventoryListParams => ({
  status: s.status as InventoryListParams['status'],
  kind: s.kind as InventoryListParams['kind'],
  location: s.location,
  sort: s.sort ?? InventorySort.opened,
  desc: s.desc ?? true,
  page: s.page ?? 1,
  size: s.size ?? 50,
});

export const inventoryViewSearch = z.object({ show: codes(inventoryShowLabels), ...paging });

export type InventoryViewSearch = z.infer<typeof inventoryViewSearch>;

/** A count's page opens on what must be resolved, 50 tags a page. */
export const viewWithDefaults = (s: InventoryViewSearch): InventoryView => ({
  show: (s.show ?? 'Discrepancies') as InventoryView['show'],
  page: s.page ?? 1,
  size: s.size ?? 50,
});
