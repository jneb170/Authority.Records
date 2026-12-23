// The counts of the property room (roadmap 1.11, D19; /api/v1/evidence-inventories): inventories and audits, their scans, and
// their discrepancy report. Kept beside api.ts, whose key factory they share, so a custody act refreshes a count's lines too.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { evidenceKeys } from './api';
import type { InventoryKind, InventoryShow, InventoryStatus } from './labels';

export type Inventory = components['schemas']['EvidenceInventoryDto'];
export type InventoryLine = components['schemas']['EvidenceInventoryLineDto'];
export type InventoryListItem = components['schemas']['EvidenceInventoryListItemDto'];
export type ScannedTag = components['schemas']['EvidenceInventoryTagDto'];
export type OpenInventoryRequest = components['schemas']['OpenEvidenceInventoryRequest'];

/** The refusal of a second open count of the same locations (409). */
export const countOpenCode = 'evidence-inventory.open';

export interface InventoryListParams {
  status?: InventoryStatus | undefined;
  kind?: InventoryKind | undefined;
  /** A storage location's id: counts of it and of every one beneath it. */
  location?: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

export interface InventoryView {
  show: InventoryShow;
  page: number;
  size: number;
}

export const inventoryKeys = {
  all: [...evidenceKeys.all, 'inventories'] as const,
  list: (params: InventoryListParams) => [...evidenceKeys.all, 'inventories', 'list', params] as const,
  detail: (id: string) => [...evidenceKeys.all, 'inventories', 'detail', id] as const,
  view: (id: string, view: InventoryView) => [...evidenceKeys.all, 'inventories', 'detail', id, view] as const,
};

/** Who may be named as a count's witness: every other active user of the agency, whatever their role, for who may open one. */
export const inventoryWitnessesQuery = queryOptions({
  queryKey: [...evidenceKeys.all, 'inventories', 'witnesses'],
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/evidence-inventories/witnesses', { signal })),
});

export const inventoryListQuery = (params: InventoryListParams) =>
  queryOptions({
    queryKey: inventoryKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/evidence-inventories', {
          signal,
          params: {
            query: {
              Status: params.status,
              Kind: params.kind,
              LocationId: params.location,
              Sort: params.sort,
              Descending: params.desc,
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

export const inventoryQuery = (id: string, view: InventoryView) =>
  queryOptions({
    queryKey: inventoryKeys.view(id, view),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/evidence-inventories/{id}', {
          signal,
          params: { path: { id }, query: { show: view.show, page: view.page, pageSize: view.size } },
        }),
      ),
    placeholderData: keepPreviousData,
  });

export const openInventory = (body: OpenInventoryRequest) =>
  unwrap(() => api.POST('/api/v1/evidence-inventories', { body }));

export const recordScans = (id: string, locationId: string, tags: string[]) =>
  unwrap(() =>
    api.POST('/api/v1/evidence-inventories/{id}/scans', { params: { path: { id } }, body: { locationId, tags } }),
  );

export const completeInventory = (id: string) =>
  unwrap(() => api.POST('/api/v1/evidence-inventories/{id}/complete', { params: { path: { id } } }));

export const cancelInventory = (id: string, reason: string) =>
  unwrap(() => api.POST('/api/v1/evidence-inventories/{id}/cancel', { params: { path: { id } }, body: { reason } }));

/** A completed count's discrepancy report; `recipient` is who the copy is for, if said. */
export const printInventory = (id: string, recipient: string | null) => () =>
  api.POST('/api/v1/evidence-inventories/{id}/print', {
    params: { path: { id } },
    body: { recipient },
    parseAs: 'blob',
  });
