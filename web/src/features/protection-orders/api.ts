// Protection orders over /api/v1/protection-orders (Modules.Records.UI/Api/ProtectionOrderApiEndpoints.cs). One
// query-key factory, so a later write invalidates exactly what it changed. Nothing confidential is read here: the
// order's view carries no protected person's contact details or place descriptions (D11), and nothing about a person
// travels in a URL but a name id (Documents/specs/1.18-protection-orders.md).
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import type { LockRoutes } from '../../locks/useRecordLock';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { OrderSource, StatusFilter } from './labels';
import type { ConfidentialBody } from './confidentialForm';
import type { CreateOrderBody, OrderDetails } from './orderForm';

export type ProtectionOrder = components['schemas']['ProtectionOrderDto'];
export type ProtectionOrderListItem = components['schemas']['ProtectionOrderListItemDto'];
export type ProtectionOrderOnName = components['schemas']['ProtectionOrderOnNameDto'];
export type ProtectionOrderOptions = components['schemas']['ProtectionOrderOptionsDto'];
export type NameSummary = components['schemas']['ProtectionOrderNameSummaryDto'];

/** The list's filters, sort and page, as they appear in the URL (listSearch.ts). */
export interface ProtectionOrderListParams {
  q?: string | undefined;
  status?: StatusFilter | undefined;
  served?: boolean | undefined;
  source?: OrderSource | undefined;
  nameId?: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (ProtectionOrderSortFields). */
export const ProtectionOrderSort = {
  expires: 'expires',
  issued: 'issued',
  received: 'received',
  recordNumber: 'num',
} as const;

export const protectionOrderKeys = {
  all: ['protection-orders'] as const,
  list: (params: ProtectionOrderListParams) => ['protection-orders', 'list', params] as const,
  detail: (id: string) => ['protection-orders', 'detail', id] as const,
  byNumber: (n: number) => ['protection-orders', 'by-number', n] as const,
  options: ['protection-orders', 'options'] as const,
  onName: (nameId: string) => ['protection-orders', 'on-name', nameId] as const,
};

export const protectionOrderListQuery = (params: ProtectionOrderListParams) =>
  queryOptions({
    queryKey: protectionOrderKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/protection-orders', {
          signal,
          params: {
            query: {
              Search: params.q || undefined,
              Status: params.status ? [params.status] : undefined,
              Served: params.served,
              ReceivedFrom: params.source,
              NameId: params.nameId,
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

export const protectionOrderQuery = (id: string) =>
  queryOptions({
    queryKey: protectionOrderKeys.detail(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/protection-orders/{id}', { signal, params: { path: { id } } })),
  });

/** One order by its record number: the audit log's links use the number (AuditLogQueryExecutor). */
export const protectionOrderByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: protectionOrderKeys.byNumber(recordNumber),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/protection-orders/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }),
      ),
  });

/** The orders on a person's name record, in force first (the name profile's section). */
export const protectionOrdersOnNameQuery = (nameId: string) =>
  queryOptions({
    queryKey: protectionOrderKeys.onName(nameId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/{id}/protection-orders', { signal, params: { path: { id: nameId } } })),
  });

/** The lists the form offers the agency (types for its state, conditions, relationships, service methods). */
export const protectionOrderOptionsQuery = () =>
  queryOptions({
    queryKey: protectionOrderKeys.options,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/protection-orders/options', { signal })),
    staleTime: 5 * 60_000,
  });

/**
 * The 201 of an order entered: its id, record number and advisories. A role that may enter orders but not read them gets
 * { recordNumber } only, so the id may be missing however the document types it.
 */
export type CreatedProtectionOrder = Partial<components['schemas']['CreateProtectionOrderResult']> &
  Pick<components['schemas']['CreateProtectionOrderResult'], 'recordNumber'>;

/** Enters an order: 201 with its id, record number and advisories, or the record number only (a role that may not read it). */
export const createProtectionOrder = (body: CreateOrderBody): Promise<CreatedProtectionOrder> =>
  unwrap(() => api.POST('/api/v1/protection-orders', { body }));

/** The new order's id, when the answer carries it (a role that may not read orders gets the record number only). */
export const createdOrderId = (result: CreatedProtectionOrder): string | undefined => result.id || undefined;

/** Corrects an order under the lock: the order read back (its advisories and new version), or nothing (may not read it). */
export const saveProtectionOrder = (id: string, details: OrderDetails, expectedVersion: string | undefined) =>
  unwrap(() =>
    api.PUT('/api/v1/protection-orders/{id}', {
      params: { path: { id } },
      body: { details, expectedVersion: expectedVersion ?? null },
    }),
  );

/** The order's lock steps (POST, renew, DELETE); the take-over is takeOverRoutes.ts', next to the release route. */
export const protectionOrderLockRoutes = (id: string): LockRoutes => ({
  acquire: () => unwrap(() => api.POST('/api/v1/protection-orders/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/protection-orders/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/protection-orders/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/protection-orders/${encodeURIComponent(id)}/lock`,
});

/**
 * The order's confidential details (D11), read only when a holder of protection-order.confidential asks for them: each
 * read is its own entry in the access audit. Its key is outside protectionOrderKeys.all, so a write to the order never
 * reads them again unasked; nothing refetches them on focus or reconnect, and they leave the cache once no screen shows
 * them.
 */
export const protectionOrderConfidentialKey = (id: string) => ['protection-order-confidential', id] as const;

export const protectionOrderConfidentialQuery = (id: string) =>
  queryOptions({
    queryKey: protectionOrderConfidentialKey(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/protection-orders/{id}/confidential', { signal, params: { path: { id } } })),
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    retry: false,
  });

/** Saves the confidential details under the order's lock (204). Replaces every contact and description of the order. */
export const saveProtectionOrderConfidential = (id: string, body: ConfidentialBody) =>
  unwrap(() => api.PUT('/api/v1/protection-orders/{id}/confidential', { params: { path: { id } }, body }));

// The history's entries (Documents/specs/1.18-protection-orders.md, D16 to D20): each its own request, refused while
// another user holds the order's lock. They answer with the new entry's id (201), or the advisories of the order's
// rule (the expiry); the screen reads the order again to show the history as the server now has it.
type Bodies = components['schemas'];
const orderPath = (id: string) => ({ params: { path: { id } } });

export const historyCalls = {
  service: (id: string, entry: Bodies['ProtectionOrderServiceInput']) =>
    unwrap(() => api.POST('/api/v1/protection-orders/{id}/service', { ...orderPath(id), body: { entry } })),
  modification: (id: string, modification: Bodies['ProtectionOrderModificationInput']) =>
    unwrap(() =>
      api.POST('/api/v1/protection-orders/{id}/modifications', { ...orderPath(id), body: { modification } }),
    ),
  expiry: (id: string, change: Bodies['ProtectionOrderExpiryChangeInput']) =>
    unwrap(() => api.POST('/api/v1/protection-orders/{id}/expiry', { ...orderPath(id), body: { change } })),
  custody: (id: string, notice: Bodies['ProtectionOrderCustodyNoticeInput']) =>
    unwrap(() => api.POST('/api/v1/protection-orders/{id}/custody-notices', { ...orderPath(id), body: { notice } })),
  termination: (id: string, termination: Bodies['ProtectionOrderTerminationInput']) =>
    unwrap(() => api.POST('/api/v1/protection-orders/{id}/terminations', { ...orderPath(id), body: { termination } })),
  related: (id: string, link: Bodies['ProtectionOrderRelatedOrderInput']) =>
    unwrap(() => api.POST('/api/v1/protection-orders/{id}/related', { ...orderPath(id), body: { link } })),
  unlinkRelated: (id: string, linkId: string) =>
    unwrap(() => api.DELETE('/api/v1/protection-orders/{id}/related/{linkId}', { params: { path: { id, linkId } } })),
  links: (id: string, incidentId: string | null, arrestId: string | null) =>
    unwrap(() => api.PUT('/api/v1/protection-orders/{id}/links', { ...orderPath(id), body: { incidentId, arrestId } })),
  withdraw: (id: string, kind: WithdrawableKind, entryId: string, reason: string) => {
    const body = { reason };
    switch (kind) {
      case 'service':
        return unwrap(() =>
          api.POST('/api/v1/protection-orders/{id}/service/{entryId}/withdraw', {
            params: { path: { id, entryId } },
            body,
          }),
        );
      case 'modification':
        return unwrap(() =>
          api.POST('/api/v1/protection-orders/{id}/modifications/{modificationId}/withdraw', {
            params: { path: { id, modificationId: entryId } },
            body,
          }),
        );
      case 'custody':
        return unwrap(() =>
          api.POST('/api/v1/protection-orders/{id}/custody-notices/{noticeId}/withdraw', {
            params: { path: { id, noticeId: entryId } },
            body,
          }),
        );
      case 'termination':
        return unwrap(() =>
          api.POST('/api/v1/protection-orders/{id}/terminations/{terminationId}/withdraw', {
            params: { path: { id, terminationId: entryId } },
            body,
          }),
        );
    }
  },
};

export type WithdrawableKind = 'service' | 'modification' | 'custody' | 'termination';
