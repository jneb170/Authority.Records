// Protection orders over /api/v1/protection-orders (Modules.Records.UI/Api/ProtectionOrderApiEndpoints.cs). One
// query-key factory, so a later write invalidates exactly what it changed. Nothing confidential is read here: the
// order's view carries no protected person's contact details or place descriptions (D11), and nothing about a person
// travels in a URL but a name id (Documents/specs/1.18-protection-orders.md).
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { OrderSource, StatusFilter } from './labels';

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
